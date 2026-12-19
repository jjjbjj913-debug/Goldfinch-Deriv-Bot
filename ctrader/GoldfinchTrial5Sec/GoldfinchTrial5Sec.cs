using System;
using cAlgo.API;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchTrial5Sec : Robot
    {
        private const string Label = "GOLDFINCH_TRIAL_5SEC";
        private Position _position;
        private DateTime _closeAtUtc;
        private bool _closeRequested;

        [Parameter("Volume (lots)", DefaultValue = 0.01, MinValue = 0.01, Step = 0.01)]
        public double VolumeLots { get; set; }

        protected override void OnStart()
        {
            if (Account.IsLive)
            {
                Print("TRIAL BLOCKED: live account detected. This test is demo-only.");
                Stop();
                return;
            }

            double requested = Symbol.QuantityToVolumeInUnits(VolumeLots);
            double volume = Symbol.NormalizeVolumeInUnits(requested, RoundingMode.Down);
            if (volume < Symbol.VolumeInUnitsMin || volume > Symbol.VolumeInUnitsMax)
            {
                Print("TRIAL FAILED: requested volume {0} units is outside symbol limits {1}..{2}.",
                    volume, Symbol.VolumeInUnitsMin, Symbol.VolumeInUnitsMax);
                Stop();
                return;
            }

            var random = new Random(unchecked((int)DateTime.UtcNow.Ticks));
            TradeType direction = random.Next(0, 2) == 0 ? TradeType.Buy : TradeType.Sell;

            Print("TRIAL START: symbol={0} | direction={1} | volume={2} units | planned hold=5 seconds | DEMO ONLY.",
                SymbolName, direction, volume);

            TradeResult result = ExecuteMarketOrder(direction, SymbolName, volume, Label);
            if (result == null || !result.IsSuccessful || result.Position == null)
            {
                Print("TRIAL ORDER FAILED: {0}", result == null ? "No trade result returned." : result.Error.ToString());
                Stop();
                return;
            }

            _position = result.Position;
            _closeAtUtc = DateTime.UtcNow.AddSeconds(5);
            Print("TRIAL ORDER OPENED: position={0} | entry={1} | direction={2}.",
                _position.Id, _position.EntryPrice, direction);

            Timer.Start(1);
            Print("TRIAL TIMER STARTED: close attempt scheduled after 5 seconds.");
        }

        protected override void OnTimer()
        {
            if (_position == null)
            {
                Timer.Stop();
                Stop();
                return;
            }

            if (DateTime.UtcNow < _closeAtUtc)
                return;

            if (_closeRequested)
                Print("TRIAL CLOSE RETRY: previous close attempt did not complete.");
            _closeRequested = true;

            Position stillOpen = Positions.Find(Label, SymbolName);
            if (stillOpen == null)
            {
                Print("TRIAL POSITION NO LONGER OPEN: stopping test instance.");
                Timer.Stop();
                Stop();
                return;
            }

            Print("TRIAL CLOSE: position={0} | elapsed target reached | gross={1:F2} | net={2:F2}.",
                stillOpen.Id, stillOpen.GrossProfit, stillOpen.NetProfit);

            TradeResult close = ClosePosition(stillOpen);
            if (close == null || !close.IsSuccessful)
            {
                Print("TRIAL CLOSE FAILED: {0}. Will retry on the next timer tick.",
                    close == null ? "No trade result returned." : close.Error.ToString());
                return;
            }

            Print("TRIAL CLOSE SUCCEEDED: position={0}. Stopping trial bot.", stillOpen.Id);
            Timer.Stop();
            Stop();
        }

        protected override void OnStop()
        {
            Timer.Stop();
            Print("GOLDFINCH 5-SECOND TRIAL STOPPED.");
        }
    }
}