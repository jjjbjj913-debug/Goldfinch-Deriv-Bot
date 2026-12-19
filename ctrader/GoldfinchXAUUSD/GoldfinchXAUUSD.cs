using System;
using System.Collections.Generic;
using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchXAUUSD : Robot
    {
        private const string BotLabel = "GOLDFINCH_XAUUSD";
        private const int AtrPeriod = 14;
        private const int Horizon = 5;
        private const int HistoryWindow = 240;
        private const double StopAtr = 1.5;
        private const double MinVote = 0.60;
        private const double SessionDrawdownLimit = 0.04;

        [Parameter("Enable trading (demo only)", DefaultValue = false)]
        public bool EnableTrading { get; set; }

        [Parameter("Required symbol", DefaultValue = "XAUUSD")]
        public string RequiredSymbol { get; set; }

        [Parameter("Volume (lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double VolumeLots { get; set; }

        [Parameter("Take profit (ATR)", DefaultValue = 1.0, MinValue = 0.5, MaxValue = 2.0, Step = 0.1)]
        public double TargetAtr { get; set; }

        [Parameter("Maximum consecutive losses", DefaultValue = 3, MinValue = 1, MaxValue = 3)]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Cooldown after trade (minutes)", DefaultValue = 30, MinValue = 0, MaxValue = 240)]
        public int CooldownMinutes { get; set; }

        private Bars _hourBars;
        private double _sessionStartEquity;
        private int _consecutiveLosses;
        private DateTime _lastTradeClose = DateTime.MinValue;
        private bool _halted;

        protected override void OnStart()
        {
            if (!string.Equals(SymbolName, RequiredSymbol, StringComparison.OrdinalIgnoreCase))
            {
                Print("BLOCKED: attach only to {0}. Current chart: {1}", RequiredSymbol, SymbolName);
                Stop();
                return;
            }

            if (Account.IsLive)
            {
                Print("BLOCKED: Goldfinch is demo-account only. No orders will be sent.");
                Stop();
                return;
            }

            _sessionStartEquity = Account.Equity;
            _hourBars = MarketData.GetBars(TimeFrame.Hour);
            Positions.Closed += OnPositionClosed;

            Print("GOLDFINCH XAUUSD CFD initialized | DEMO ONLY | enabled={0}", EnableTrading);
            Print("Strategy: rolling parameter selection, validation + blind holdout, H1 trend filter.");
            Print("Risk: one position, SL={0} ATR, TP={1} ATR, halt after {2} consecutive losses or 4% session drawdown.",
                StopAtr, TargetAtr, MaxConsecutiveLosses);

            if (!EnableTrading)
                Print("SAFE MODE: Enable trading is false. Signals will be scanned but no orders will be placed.");
        }

        protected override void OnBarClosed()
        {
            if (_halted || Bars.Count < 280 || _hourBars == null || _hourBars.Count < 55)
                return;

            if (Account.IsLive)
            {
                Halt("account changed to live");
                return;
            }

            if (Account.Equity <= _sessionStartEquity * (1.0 - SessionDrawdownLimit))
            {
                Halt("4% session drawdown limit reached");
                return;
            }

            if (_consecutiveLosses >= MaxConsecutiveLosses)
            {
                Halt("maximum consecutive losses reached");
                return;
            }

            int index = Bars.Count - 1;
            double atr = AtrAt(Bars, index, AtrPeriod);
            double baseAtr = AverageAtr(Bars, index, 100);
            if (atr <= 0 || baseAtr <= 0)
                return;

            double regime = atr / baseAtr;
            if (regime < 0.5 || regime > 3.0)
            {
                Print("FILTER: volatility regime rejected ({0:F2}).", regime);
                return;
            }

            double h1Mean = MeanClose(_hourBars, _hourBars.Count - 1, 50);
            double lastClose = Bars.ClosePrices[index];
            if (h1Mean <= 0)
                return;

            ScanResult scan = Scan(index);
            if (scan == null || scan.Direction == 0 || scan.VoteShare < MinVote)
            {
                Print("NO TRADE: no validated directional consensus.");
                return;
            }

            if ((scan.Direction > 0 && lastClose < h1Mean) ||
                (scan.Direction < 0 && lastClose > h1Mean))
            {
                Print("FILTER: H1 trend disagrees with signal.");
                return;
            }

            Print("SIGNAL: {0} | vote={1:P0} | score={2:F3}R | ATR={3:F2} | regime={4:F2}",
                scan.Direction > 0 ? "BUY" : "SELL", scan.VoteShare, scan.Score, atr, regime);

            if (!EnableTrading)
                return;

            if (Positions.FindAll(BotLabel, SymbolName).Length >= 1)
            {
                Print("RISK BLOCK: a Goldfinch position is already open.");
                return;
            }

            if (_lastTradeClose != DateTime.MinValue &&
                (Server.Time - _lastTradeClose).TotalMinutes < CooldownMinutes)
            {
                Print("RISK BLOCK: cooldown active.");
                return;
            }

            double volume = Symbol.NormalizeVolumeInUnits(
                Symbol.QuantityToVolumeInUnits(VolumeLots), RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin)
            {
                Print("RISK BLOCK: requested volume is below symbol minimum.");
                return;
            }

            double stopPips = (StopAtr * atr) / Symbol.PipSize;
            double takePips = (TargetAtr * atr) / Symbol.PipSize;
            if (stopPips <= 0 || takePips <= 0)
                return;

            TradeType type = scan.Direction > 0 ? TradeType.Buy : TradeType.Sell;
            TradeResult result = ExecuteMarketOrder(type, SymbolName, volume, BotLabel,
                stopPips, takePips, "Goldfinch rolling CFD signal");

            if (result == null || !result.IsSuccessful)
                Print("ORDER FAILED: {0}", result == null ? "no trade result" : result.Error.ToString());
            else
                Print("ORDER OPENED: {0} {1} units | SL {2:F1} pips | TP {3:F1} pips",
                    type, volume, stopPips, takePips);
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            Position p = args.Position;
            if (p.Label != BotLabel || p.SymbolName != SymbolName)
                return;

            _lastTradeClose = Server.Time;
            if (p.NetProfit < 0)
                _consecutiveLosses++;
            else if (p.NetProfit > 0)
                _consecutiveLosses = 0;

            Print("POSITION CLOSED: net={0:F2} | consecutive losses={1}",
                p.NetProfit, _consecutiveLosses);

            if (_consecutiveLosses >= MaxConsecutiveLosses)
                Halt("three consecutive losing trades; manual restart required");
        }

        private void Halt(string reason)
        {
            if (_halted)
                return;
            _halted = true;
            Print("GOLDFINCH HALTED: {0}. Stop the instance and review before restarting.", reason);
            Stop();
        }

        private sealed class Metrics
        {
            public int Count;
            public int Wins;
            public double Expectancy;
            public double WinRate => Count == 0 ? 0 : (double)Wins / Count;
        }

        private sealed class Candidate
        {
            public int Fast;
            public int Slow;
            public int Momentum;
            public bool Reverse;
            public int Direction;
            public double Score;
        }

        private sealed class ScanResult
        {
            public int Direction;
            public double VoteShare;
            public double Score;
        }

        private ScanResult Scan(int current)
        {
            int first = Math.Max(110, current - HistoryWindow);
            int usable = current - first - Horizon - 2;
            if (usable < 80)
                return null;

            int fitEnd = first + (int)(usable * 0.60);
            int validationEnd = first + (int)(usable * 0.80);
            double buyWeight = 0, sellWeight = 0;
            Candidate bestBuy = null, bestSell = null;

            for (int fast = 3; fast <= 8; fast++)
            for (int slow = 15; slow <= 40; slow += 5)
            for (int momentum = 2; momentum <= 5; momentum++)
            for (int reverse = 0; reverse <= 1; reverse++)
            {
                int nowDirection = SignalAt(current, fast, slow, momentum, reverse == 1);
                if (nowDirection == 0)
                    continue;

                Metrics fit = Evaluate(first, fitEnd - Horizon, fast, slow, momentum, reverse == 1);
                Metrics validation = Evaluate(fitEnd + 1, validationEnd - Horizon, fast, slow, momentum, reverse == 1);
                Metrics blind = Evaluate(validationEnd + 1, current - Horizon - 1,
                    fast, slow, momentum, reverse == 1);

                if (fit.Count < 8 || validation.Count < 4 || blind.Count < 3)
                    continue;
                if (fit.Expectancy <= 0 || validation.Expectancy <= 0 || blind.Expectancy <= 0)
                    continue;
                if (fit.WinRate < 0.48 || validation.WinRate < 0.48 || blind.WinRate < 0.48)
                    continue;

                double score = Math.Min(fit.Expectancy, Math.Min(validation.Expectancy, blind.Expectancy));
                if (score <= 0)
                    continue;

                Candidate candidate = new Candidate
                {
                    Fast = fast, Slow = slow, Momentum = momentum, Reverse = reverse == 1,
                    Direction = nowDirection, Score = score
                };

                if (nowDirection > 0)
                {
                    buyWeight += score;
                    if (bestBuy == null || score > bestBuy.Score) bestBuy = candidate;
                }
                else
                {
                    sellWeight += score;
                    if (bestSell == null || score > bestSell.Score) bestSell = candidate;
                }
            }

            double total = buyWeight + sellWeight;
            if (total <= 0)
                return null;

            double buyShare = buyWeight / total;
            double sellShare = sellWeight / total;
            if (buyShare >= MinVote && bestBuy != null)
                return new ScanResult { Direction = 1, VoteShare = buyShare, Score = bestBuy.Score };
            if (sellShare >= MinVote && bestSell != null)
                return new ScanResult { Direction = -1, VoteShare = sellShare, Score = bestSell.Score };
            return null;
        }

        private Metrics Evaluate(int from, int to, int fast, int slow, int momentum, bool reverse)
        {
            Metrics result = new Metrics();
            int end = Math.Min(to, Bars.Count - Horizon - 1);
            for (int i = from; i <= end; i++)
            {
                int direction = SignalAt(i, fast, slow, momentum, reverse);
                if (direction == 0)
                    continue;

                double atr = AtrAt(Bars, i, AtrPeriod);
                if (atr <= 0)
                    continue;

                double entry = Bars.ClosePrices[i];
                double stop = StopAtr * atr;
                double target = TargetAtr * atr;
                double r = 0;
                bool finished = false;

                for (int k = 1; k <= Horizon; k++)
                {
                    int j = i + k;
                    double high = Bars.HighPrices[j];
                    double low = Bars.LowPrices[j];

                    // Conservative tie-break: if SL and TP are both touched in one candle, count SL first.
                    bool stopHit = direction > 0 ? low <= entry - stop : high >= entry + stop;
                    bool targetHit = direction > 0 ? high >= entry + target : low <= entry - target;
                    if (stopHit)
                    {
                        r = -1.0;
                        finished = true;
                        break;
                    }
                    if (targetHit)
                    {
                        r = target / stop;
                        finished = true;
                        break;
                    }
                }

                if (!finished)
                {
                    double exit = Bars.ClosePrices[i + Horizon];
                    r = direction * (exit - entry) / stop;
                    if (r > target / stop) r = target / stop;
                    if (r < -1.0) r = -1.0;
                }

                // A small fixed R-cost penalty approximates spread/commission; live costs vary by broker.
                r -= 0.03;
                result.Count++;
                result.Expectancy += r;
                if (r > 0) result.Wins++;
            }

            if (result.Count > 0)
                result.Expectancy /= result.Count;
            return result;
        }

        private int SignalAt(int index, int fast, int slow, int momentum, bool reverse)
        {
            if (index < slow || index < momentum)
                return 0;

            double fastMean = MeanClose(Bars, index, fast);
            double slowMean = MeanClose(Bars, index, slow);
            double change = Bars.ClosePrices[index] - Bars.ClosePrices[index - momentum];
            int direction = fastMean > slowMean && change > 0 ? 1 :
                            fastMean < slowMean && change < 0 ? -1 : 0;
            return reverse ? -direction : direction;
        }

        private double AtrAt(Bars bars, int index, int period)
        {
            if (index < period)
                return 0;
            double sum = 0;
            for (int i = index - period + 1; i <= index; i++)
            {
                double highLow = bars.HighPrices[i] - bars.LowPrices[i];
                double highPrev = Math.Abs(bars.HighPrices[i] - bars.ClosePrices[i - 1]);
                double lowPrev = Math.Abs(bars.LowPrices[i] - bars.ClosePrices[i - 1]);
                sum += Math.Max(highLow, Math.Max(highPrev, lowPrev));
            }
            return sum / period;
        }

        private double AverageAtr(Bars bars, int index, int lookback)
        {
            if (index < lookback + AtrPeriod)
                return 0;
            double sum = 0;
            for (int i = index - lookback + 1; i <= index; i++)
                sum += AtrAt(bars, i, AtrPeriod);
            return sum / lookback;
        }

        private double MeanClose(Bars bars, int index, int period)
        {
            if (index - period + 1 < 0)
                return 0;
            double sum = 0;
            for (int i = index - period + 1; i <= index; i++)
                sum += bars.ClosePrices[i];
            return sum / period;
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnPositionClosed;
            Print("GOLDFINCH stopped. Consecutive losses this run: {0}", _consecutiveLosses);
        }
    }
}