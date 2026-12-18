//+------------------------------------------------------------------+
//| XAU_ScanScalper_v8_0_Rolling.mq5 - XAUUSD only (attach to a gold chart)
//| Flow:
//|  1. While flat, scan the last 500 CLOSED candles PLUS the current forming candle
//|     (rules x horizons x targets = millions of combinations, counted and printed).
//|  2. Fit / validation / blind-test maths -> weighted vote -> BUY or SELL.
//|  3. No good direction? Rescan immediately (the window now includes the newer price) until there is one.
//|  4. Place the trade. Each position is closed the moment its net P/L is above 0.0.
//|  5. All flat again -> back to step 1.
//| The scan is capped at InpScanMaxSec seconds (default 30); it normally finishes far sooner.
//+------------------------------------------------------------------+
#property version "8.00"
#property strict
#include <Trade\Trade.mqh>

input ENUM_TIMEFRAMES InpTF = PERIOD_M1;
input long   InpMagic        = 550057;
input int    InpMaxSpread    = 50;       // points
input int    InpDeviation    = 30;
input int    InpOrders       = 3;        // orders per signal
input int    InpMaxPos       = 6;        // max simultaneous positions
input double InpRiskPct      = 0.50;     // % equity at risk if all orders of a signal hit the stop
input double InpFixedLot     = 0.0;
input double InpMaxLot       = 1.0;
input double InpMinFreeMgn   = 30.0;     // % equity kept free
input double InpBasketLoss   = 2.0;      // % of balance floating loss -> close all
input double InpDailyDD      = 4.0;
input double InpWeeklyDD     = 8.0;

input double InpStopATR      = 1.5;      // safety stop in ATR (0 = none)
input bool   InpQuickProfit  = true;     // close ANY position as soon as its net P/L is above InpMinProfit
input double InpMinProfit    = 0.0;
input bool   InpNetComm      = true;     // net P/L must also cover estimated commission
input bool   InpUseTP        = false;    // also attach the rule's target as a broker-side take-profit
input int    InpMaxHold      = 10;       // fallback time exit (bars) when the rule gives none
input bool   InpTrail        = false;    // breakeven + trailing (only useful when InpQuickProfit = false)
input double InpBEFrac       = 0.50;
input double InpTrailStart   = 0.75;
input double InpTrailDist    = 0.35;

input int    InpScanMaxSec   = 30;       // hard cap on one scan
input int    InpRescanMs     = 250;      // pause between failed scans (lets price move)
input int    InpTimerMs      = 100;
input int    InpMaxLossCycles= 3;        // consecutive losing cycles before a pause
input int    InpPauseBars    = 30;
input bool   InpUseSession   = false;    // SERVER hours
input int    InpSessStart    = 8;
input int    InpSessEnd      = 20;
input bool   InpUseNews      = true;
input int    InpNewsMin      = 15;

// brute force
input int    InpBars         = 500;      // closed candles (the current forming candle is added on top)
input double InpTestFrac     = 0.25;     // newest part of the window kept blind
input double InpFitFrac      = 0.60;
input int    InpFMin = 2;
input int    InpFMax = 20;
input int    InpSMin = 3;
input int    InpSMax = 60;
input int    InpMMin = 1;
input int    InpMMax = 10;
input double InpTgMin  = 0.10;
input double InpTgMax  = 1.00;
input double InpTgStep = 0.05;
input int    InpHMin = 3;
input int    InpHMax = 10;
input int    InpMinFit   = 25;
input int    InpMinVal   = 12;
input int    InpMinTest  = 5;
input double InpMinHit   = 0.52;
input double InpMinScore = 0.005;        // min expectancy per trade in ATR
input int    InpTopK     = 15;
input int    InpMinCombos= 1;
input double InpMinVote  = 0.60;
input int    InpAtr = 14;
input int    InpRegime = 100;
input double InpMinRatio = 0.5;
input double InpMaxRatio = 3.0;
input bool   InpHTF = true;
input ENUM_TIMEFRAMES InpHTFTf = PERIOD_M15;
input int    InpHTFPer = 50;

struct BF { int f, s, m, mode, h; double tg, score, hit; int dir; };
CTrade   trade;
BF       g_top[]; int g_topN = 0;
datetime g_cool = 0, g_pause = 0, g_day = 0, g_week = 0, g_newsT = 0;
int      g_dir = 0, g_hold = 0, g_lossCycles = 0, g_failedScans = 0;
double   g_atr = 0, g_tg = 0, g_dayEq = 0, g_weekEq = 0, g_cycleBal = 0, g_lotFactor = 1.0;
bool     g_dayHalt = false, g_weekHalt = false, g_hadPos = false, g_newsBlk = false, g_timedOut = false;
long     g_combos = 0;
uint     g_lastScanEnd = 0;
string   g_why = "";

int OnInit()
  {
   trade.SetExpertMagicNumber(InpMagic);
   trade.SetDeviationInPoints(InpDeviation);
   trade.SetTypeFillingBySymbol(_Symbol);
   if(StringFind(_Symbol, "XAU") < 0 && StringFind(_Symbol, "GOLD") < 0)
      Print("WARNING: built for XAUUSD, chart symbol is ", _Symbol);
   g_cycleBal = AccountInfoDouble(ACCOUNT_BALANCE);
   EventSetMillisecondTimer(MathMax(50, InpTimerMs));
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason) { EventKillTimer(); }

int Count()
  {
   int c = 0;
   for(int i = PositionsTotal() - 1; i >= 0; i--)
      if(PositionGetTicket(i) > 0 && PositionGetString(POSITION_SYMBOL) == _Symbol &&
         PositionGetInteger(POSITION_MAGIC) == InpMagic) c++;
   return c;
  }

void CloseAll(string why)
  {
   Print("Close all: ", why);
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t > 0 && PositionGetString(POSITION_SYMBOL) == _Symbol && PositionGetInteger(POSITION_MAGIC) == InpMagic)
         trade.PositionClose(t);
     }
  }

void RiskState()
  {
   datetime d = iTime(_Symbol, PERIOD_D1, 0), w = iTime(_Symbol, PERIOD_W1, 0);
   double eq = AccountInfoDouble(ACCOUNT_EQUITY);
   if(d != g_day)  { g_day = d;  g_dayEq = eq;  g_dayHalt = false; }
   if(w != g_week) { g_week = w; g_weekEq = eq; g_weekHalt = false; }
   if(!g_dayHalt && InpDailyDD > 0 && eq <= g_dayEq * (1 - InpDailyDD / 100))     { g_dayHalt = true;  CloseAll("daily DD"); }
   if(!g_weekHalt && InpWeeklyDD > 0 && eq <= g_weekEq * (1 - InpWeeklyDD / 100)) { g_weekHalt = true; CloseAll("weekly DD"); }
  }

double Commission()   // position selected; estimated round-turn cost
  {
   if(!InpNetComm || !HistorySelectByPosition((ulong)PositionGetInteger(POSITION_IDENTIFIER))) return 0;
   double c = 0;
   for(int i = HistoryDealsTotal() - 1; i >= 0; i--)
     {
      ulong tk = HistoryDealGetTicket(i);
      if(tk > 0 && HistoryDealGetInteger(tk, DEAL_ENTRY) == DEAL_ENTRY_IN)
         c += HistoryDealGetDouble(tk, DEAL_COMMISSION) + HistoryDealGetDouble(tk, DEAL_FEE);
     }
   return 2.0 * MathAbs(c);
  }

void TrailPosition(ulong t)
  {
   double tp = PositionGetDouble(POSITION_TP), op = PositionGetDouble(POSITION_PRICE_OPEN), sl = PositionGetDouble(POSITION_SL);
   if(tp <= 0) return;
   bool buy = (PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY);
   double tpd = MathAbs(tp - op);
   if(tpd <= 0) return;
   double px = SymbolInfoDouble(_Symbol, buy ? SYMBOL_BID : SYMBOL_ASK);
   double moved = buy ? px - op : op - px;
   if(moved < InpBEFrac * tpd) return;
   double spr = (double)SymbolInfoInteger(_Symbol, SYMBOL_SPREAD) * _Point;
   double cand = buy ? op + 2 * spr : op - 2 * spr;
   if(moved >= InpTrailStart * tpd)
     {
      double tr = buy ? px - InpTrailDist * tpd : px + InpTrailDist * tpd;
      cand = buy ? MathMax(cand, tr) : MathMin(cand, tr);
     }
   double minDist = (double)(SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) + 2) * _Point;
   if(MathAbs(px - cand) < minDist) return;
   cand = NormalizeDouble(cand, _Digits);
   bool better = (sl == 0) || (buy ? cand > sl + 5 * _Point : cand < sl - 5 * _Point);
   if(better) trade.PositionModify(t, cand, tp);
  }

void Manage()
  {
   double tot = 0;
   int ps = MathMax(60, PeriodSeconds(InpTF));
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t == 0 || PositionGetString(POSITION_SYMBOL) != _Symbol || PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;
      double fl = PositionGetDouble(POSITION_PROFIT) + PositionGetDouble(POSITION_SWAP);
      tot += fl;
      if(InpQuickProfit && fl > InpMinProfit && fl - Commission() > InpMinProfit)
        {
         if(trade.PositionClose(t)) PrintFormat("PROFIT CLOSE #%I64u gross %.2f", t, fl);
         continue;
        }
      int hold = g_hold > 0 ? g_hold : InpMaxHold;
      if(hold > 0 && TimeCurrent() - (datetime)PositionGetInteger(POSITION_TIME) >= hold * ps) { trade.PositionClose(t); continue; }
      if(InpTrail) TrailPosition(t);
     }
   if(InpBasketLoss > 0 && tot <= -AccountInfoDouble(ACCOUNT_BALANCE) * InpBasketLoss / 100)
     { CloseAll("basket loss"); g_pause = iTime(_Symbol, PERIOD_D1, 0) + 86400; }
  }

bool NewsBlocked()
  {
   if(!InpUseNews) return false;
   datetime now = TimeCurrent();
   if(now - g_newsT < 60) return g_newsBlk;
   g_newsT = now; g_newsBlk = false;
   MqlCalendarValue v[];
   int n = CalendarValueHistory(v, now - InpNewsMin * 60, now + InpNewsMin * 60, NULL, "USD");
   for(int i = 0; i < n; i++)
     {
      MqlCalendarEvent e;
      if(CalendarEventById(v[i].event_id, e) && e.importance == CALENDAR_IMPORTANCE_HIGH) { g_newsBlk = true; break; }
     }
   return g_newsBlk;
  }

bool InSession()
  {
   if(!InpUseSession) return true;
   MqlDateTime dt; TimeToStruct(TimeCurrent(), dt);
   if(InpSessStart <= InpSessEnd) return dt.hour >= InpSessStart && dt.hour < InpSessEnd;
   return dt.hour >= InpSessStart || dt.hour < InpSessEnd;
  }

int Sig(const MqlRates &r[], const double &p[], int i, int f, int s, int m, int mode)
  {
   double a = (p[i + 1] - p[i + 1 - f]) / f, b = (p[i + 1] - p[i + 1 - s]) / s, mm = r[i].close - r[i - m].close;
   int d = (a > b && mm > 0) ? 1 : (a < b && mm < 0) ? -1 : 0;
   return mode == 0 ? d : -d;
  }

void Insert(const BF &c, int K)
  {
   if(g_topN >= K && c.score <= g_top[g_topN - 1].score) return;
   if(g_topN < K) { ArrayResize(g_top, g_topN + 1); g_topN++; }
   int j = g_topN - 1;
   while(j > 0 && g_top[j - 1].score < c.score) { g_top[j] = g_top[j - 1]; j--; }
   g_top[j] = c;
  }

// Replays ONE rule over [i0, i1] exactly like the sweep does (stop first, then target, else horizon exit).
double EvalRule(const MqlRates &r[], const double &p[], const double &atr[], const double &spN[],
                int i0, int i1, const BF &c, int &cnt)
  {
   double sum = 0; cnt = 0;
   for(int i = i0; i <= i1 - c.h; i++)
     {
      if(atr[i] <= 0) continue;
      int d = Sig(r, p, i, c.f, c.s, c.m, c.mode);
      if(d == 0) continue;
      double hi = -DBL_MAX, lo = DBL_MAX;
      for(int k = 1; k <= c.h; k++) { hi = MathMax(hi, r[i + k].high); lo = MathMin(lo, r[i + k].low); }
      double fav = (d > 0 ? hi - r[i].close : r[i].close - lo) / atr[i];
      double adv = (d > 0 ? r[i].close - lo : hi - r[i].close) / atr[i];
      double res;
      if(InpStopATR > 0 && adv >= InpStopATR) res = -InpStopATR;
      else if(fav >= c.tg) res = c.tg;
      else res = d * (r[i + c.h].close - r[i].close) / atr[i];
      sum += res - spN[i];
      cnt++;
     }
   return cnt > 0 ? sum / cnt : 0;
  }

// Window = InpBars closed candles + the current forming candle (the newest bar, signalled on its live price).
int Scan()
  {
   uint tStart = GetTickCount();
   g_topN = 0; ArrayResize(g_top, 0); g_hold = 0; g_tg = 0; g_combos = 0; g_timedOut = false;
   int N = MathMax(60, InpBars), hMin = MathMax(1, InpHMin), hMax = MathMin(InpHMax, N / 4);
   if(hMax < hMin) { g_why = "horizon range does not fit"; return 0; }
   int nH = hMax - hMin + 1, fMin = MathMax(1, InpFMin), sMin = MathMax(2, InpSMin), mMin = MathMax(1, InpMMin);
   int warm = MathMax(MathMax(InpSMax, InpMMax), MathMax(InpAtr, InpRegime)), need = warm + N + 2;
   MqlRates r[]; ArraySetAsSeries(r, false);
   int n = CopyRates(_Symbol, InpTF, 0, need, r);
   if(n < need) { g_why = "not enough history " + IntegerToString(n) + "/" + IntegerToString(need); return 0; }

   double p[], tr[]; ArrayResize(p, n + 1); ArrayResize(tr, n + 1); p[0] = 0; tr[0] = 0;
   for(int i = 0; i < n; i++)
     {
      p[i + 1] = p[i] + r[i].close;
      double t = r[i].high - r[i].low;
      if(i > 0) t = MathMax(t, MathMax(MathAbs(r[i].high - r[i - 1].close), MathAbs(r[i].low - r[i - 1].close)));
      tr[i + 1] = tr[i] + t;
     }
   int last = n - 1, from = last - N;            // last = the current forming candle
   double atrNow = (tr[last + 1] - tr[last + 1 - InpAtr]) / InpAtr, base = (tr[last + 1] - tr[last + 1 - InpRegime]) / InpRegime;
   if(atrNow <= 0 || base <= 0) { g_why = "no volatility data"; return 0; }
   double ratio = atrNow / base;
   if(ratio < InpMinRatio || ratio > InpMaxRatio) { g_why = StringFormat("volatility regime filter (ratio %.2f)", ratio); return 0; }
   double spread = (double)SymbolInfoInteger(_Symbol, SYMBOL_SPREAD) * _Point;

   double atr[], spN[]; char ok[];
   ArrayResize(atr, n); ArrayResize(spN, n); ArrayResize(ok, n);
   ArrayInitialize(atr, 0); ArrayInitialize(spN, 0); ArrayInitialize(ok, 0);
   for(int i = from; i <= last; i++)
     {
      atr[i] = (tr[i + 1] - tr[i + 1 - InpAtr]) / InpAtr;
      ok[i] = (atr[i] > 0) ? 1 : 0;
      spN[i] = (atr[i] > 0) ? spread / atr[i] : 0;
     }
   double tgStep = MathMax(0.01, InpTgStep);
   int nT = MathMax(1, (int)MathRound((InpTgMax - InpTgMin) / tgStep) + 1);
   long perRule = (long)nT * nH;
   long totalVariants = 0;
   for(int tf = fMin; tf <= InpFMax; tf++)
      for(int ts = MathMax(sMin, tf + 1); ts <= InpSMax; ts++)
         for(int tm = mMin; tm <= InpMMax; tm++)
            totalVariants += 2 * perRule;
   long noSignalRules = 0, insufficientSamples = 0, rejectedScore = 0, rejectedHit = 0, passedVariants = 0;
   long progressInterval = MathMax(1, totalVariants / 100);
   long nextProgress = progressInterval;
   PrintFormat("GOLDFINCH_SCAN_START|MODE=ROLLING_V8|TOTAL=%I64d|HORIZONS=%d|TARGETS=%d|BARS=%d",
               totalVariants, nH, nT, N);

   // per candle & horizon: how many targets a BUY / SELL reaches, the end result, was the stop touched?
   int kB[], kS[]; double endN[]; char stB[], stS[];
   ArrayResize(kB, nH * n); ArrayResize(kS, nH * n); ArrayResize(endN, nH * n); ArrayResize(stB, nH * n); ArrayResize(stS, nH * n);
   ArrayInitialize(kB, 0); ArrayInitialize(kS, 0); ArrayInitialize(endN, 0); ArrayInitialize(stB, 0); ArrayInitialize(stS, 0);
   for(int h = 0; h < nH; h++)
     {
      int H = hMin + h;
      for(int i = from; i <= last - H; i++)
        {
         if(ok[i] == 0) continue;
         double hi = -DBL_MAX, lo = DBL_MAX;
         for(int k = 1; k <= H; k++) { hi = MathMax(hi, r[i + k].high); lo = MathMin(lo, r[i + k].low); }
         double mb = (hi - r[i].close) / atr[i], ms = (r[i].close - lo) / atr[i];
         kB[h * n + i] = MathMax(0, MathMin(nT, (int)MathFloor((mb - InpTgMin) / tgStep + 1e-9) + 1));
         kS[h * n + i] = MathMax(0, MathMin(nT, (int)MathFloor((ms - InpTgMin) / tgStep + 1e-9) + 1));
         endN[h * n + i] = (r[i + H].close - r[i].close) / atr[i];
         if(InpStopATR > 0) { stB[h * n + i] = (ms >= InpStopATR) ? 1 : 0; stS[h * n + i] = (mb >= InpStopATR) ? 1 : 0; }  // stop wins ties
        }
     }

   int testStart = from + N - (int)MathRound(N * MathMin(0.5, MathMax(0.1, InpTestFrac)));
   int selEnd = testStart - 1;
   int split = from + (int)MathRound((testStart - from) * InpFitFrac);
   char dirs[]; ArrayResize(dirs, n); ArrayInitialize(dirs, 0);
   int cKF[], cKV[]; double eKF[], eKV[];
   ArrayResize(cKF, nT + 1); ArrayResize(cKV, nT + 1); ArrayResize(eKF, nT + 1); ArrayResize(eKV, nT + 1);
   const int POOL = 50;
   uint maxMs = (uint)MathMax(1, InpScanMaxSec) * 1000;

   for(int f = fMin; f <= InpFMax && !g_timedOut; f++)
    for(int s = MathMax(sMin, f + 1); s <= InpSMax && !g_timedOut; s++)
     for(int m = mMin; m <= InpMMax && !g_timedOut; m++)
      for(int mode = 0; mode < 2; mode++)
        {
         if(GetTickCount() - tStart > maxMs) { g_timedOut = true; break; }
         g_combos += perRule;
         dirs[last] = (ok[last] != 0) ? (char)Sig(r, p, last, f, s, m, mode) : (char)0;
         if(dirs[last] == 0) noSignalRules++;
         if(g_combos >= nextProgress || g_combos >= totalVariants)
           {
            PrintFormat("GOLDFINCH_SCAN_PROGRESS|TESTED=%I64d|TOTAL=%I64d|ELAPSED_MS=%u|PASSED=%I64d|NO_SIGNAL_RULES=%I64d|INSUFFICIENT_SAMPLES=%I64d|SCORE_FAIL=%I64d|HIT_FAIL=%I64d|FIRED=%d|TOP=%d",
                        g_combos, totalVariants, GetTickCount()-tStart, passedVariants, noSignalRules, insufficientSamples, rejectedScore, rejectedHit, g_topN, g_topN);
            nextProgress += progressInterval;
           }
         if(dirs[last] == 0) continue;                      // no opinion on the current candle = cannot vote
         for(int i = from; i <= selEnd; i++) dirs[i] = (ok[i] != 0) ? (char)Sig(r, p, i, f, s, m, mode) : (char)0;
         BF bc; bc.score = -DBL_MAX; bool found = false;
         for(int h = 0; h < nH; h++)
           {
            int H = hMin + h, off = h * n, iEnd = MathMin(selEnd, last - H);
            ArrayInitialize(cKF, 0); ArrayInitialize(cKV, 0); ArrayInitialize(eKF, 0); ArrayInitialize(eKV, 0);
            int cF = 0, cV = 0; double spF = 0, spV = 0;
            for(int i = from; i <= iEnd; i++)
              {
               int d = dirs[i]; if(d == 0) continue;
               bool stp = (d > 0) ? (stB[off + i] != 0) : (stS[off + i] != 0);
               int kk = stp ? 0 : ((d > 0) ? kB[off + i] : kS[off + i]);
               double e = stp ? -InpStopATR : d * endN[off + i];
               if(i < split) { cF++; spF += spN[i]; cKF[kk]++; eKF[kk] += e; }
               else          { cV++; spV += spN[i]; cKV[kk]++; eKV[kk] += e; }
              }
            if(cF < MathMax(1, InpMinFit) || cV < MathMax(1, InpMinVal)) { insufficientSamples++; continue; }
            int pF = 0, pV = 0; double peF = 0, peV = 0;
            for(int t = 0; t < nT; t++)
              {
               pF += cKF[t]; pV += cKV[t]; peF += eKF[t]; peV += eKV[t];
               double tg = InpTgMin + t * tgStep;
               int hF = cF - pF, hV = cV - pV;
               double sc = MathMin((hF * tg + peF - spF) / cF, (hV * tg + peV - spV) / cV);
               double hr = (double)(hF + hV) / (cF + cV);
               if(sc <= InpMinScore) { rejectedScore++; continue; }
               if(hr < InpMinHit) { rejectedHit++; continue; }
               if(sc <= bc.score) continue;
               found = true; bc.score = sc; bc.hit = hr; bc.f = f; bc.s = s; bc.m = m; bc.mode = mode;
               bc.h = H; bc.tg = tg; bc.dir = dirs[last];
              }
           }
         if(found) { passedVariants++; Insert(bc, POOL); }
        }

   // BLIND TEST: only rules that also profit on the unseen newest slice survive
   int preBlind = g_topN;
   BF keep[]; int kn = 0;
   for(int k = 0; k < g_topN; k++)
     {
      int tc = 0;
      double te = EvalRule(r, p, atr, spN, testStart, last, g_top[k], tc);
      if(tc < InpMinTest || te <= 0) continue;
      BF c = g_top[k];
      c.score = MathMin(c.score, te);
      ArrayResize(keep, kn + 1); kn++;
      int j = kn - 1;
      while(j > 0 && keep[j - 1].score < c.score) { keep[j] = keep[j - 1]; j--; }
      keep[j] = c;
     }
   kn = MathMin(kn, MathMax(1, MathMin(InpTopK, POOL)));
   ArrayResize(g_top, kn);
   for(int k = 0; k < kn; k++) g_top[k] = keep[k];
   g_topN = kn;
   PrintFormat("GOLDFINCH_SCAN_DONE|MODE=ROLLING_V8|TESTED=%I64d|TOTAL=%I64d|ELAPSED_MS=%u|PASSED=%I64d|NO_SIGNAL_RULES=%I64d|INSUFFICIENT_SAMPLES=%I64d|SCORE_FAIL=%I64d|HIT_FAIL=%I64d|FIRED=%d|SURVIVORS=%d|TIMED_OUT=%s",
               g_combos, totalVariants, GetTickCount()-tStart, passedVariants, noSignalRules, insufficientSamples, rejectedScore, rejectedHit, preBlind, g_topN, g_timedOut ? "YES" : "NO");
   for(int rank = 0; rank < g_topN && rank < 5; rank++)
      PrintFormat("GOLDFINCH_SCAN_CANDIDATE|RANK=%d|FAST=%d|SLOW=%d|MOM=%d|MODE=%s|TARGET=%.2f|SCORE=%.4f|HIT=%.4f|HORIZON=%d|DIRECTION=%s",
                  rank+1, g_top[rank].f, g_top[rank].s, g_top[rank].m,
                  g_top[rank].mode == 0 ? "TREND" : "REVERSAL", g_top[rank].tg,
                  g_top[rank].score, g_top[rank].hit, g_top[rank].h,
                  g_top[rank].dir > 0 ? "BUY" : "SELL");
   if(g_topN < MathMax(1, InpMinCombos))
     { g_why = StringFormat("%d rules passed fit/validation, %d survived the blind test (need %d)", preBlind, g_topN, InpMinCombos); PrintFormat("GOLDFINCH_SCAN_BLOCKED|REASON=%s", g_why); return 0; }

   double wB = 0, wS = 0;
   for(int k = 0; k < g_topN; k++) { double w = MathMax(g_top[k].score, 1e-6); if(g_top[k].dir > 0) wB += w; else wS += w; }
   double tot = wB + wS; if(tot <= 0) { g_why = "no votes"; PrintFormat("GOLDFINCH_SCAN_BLOCKED|REASON=%s", g_why); return 0; }
   int dir = (wB / tot >= InpMinVote) ? 1 : ((wS / tot >= InpMinVote) ? -1 : 0);
   if(dir == 0) { g_why = StringFormat("vote split buy %.0f%% / sell %.0f%%", 100 * wB / tot, 100 * wS / tot); PrintFormat("GOLDFINCH_SCAN_BLOCKED|REASON=%s", g_why); return 0; }

   if(InpHTF)
     {
      double cl[]; ArraySetAsSeries(cl, false);
      if(CopyClose(_Symbol, InpHTFTf, 1, InpHTFPer, cl) == InpHTFPer)
        {
         double sm = 0; for(int i = 0; i < InpHTFPer; i++) sm += cl[i]; sm /= InpHTFPer;
         if((dir > 0 && r[last].close < sm) || (dir < 0 && r[last].close > sm)) { g_why = "higher-timeframe trend filter"; PrintFormat("GOLDFINCH_SCAN_BLOCKED|REASON=%s", g_why); return 0; }
        }
     }
   for(int k = 0; k < g_topN; k++)
      if(g_top[k].dir == dir)
        {
         g_hold = g_top[k].h; g_tg = g_top[k].tg;
         PrintFormat("GOLDFINCH_SCAN_DECISION|DIRECTION=%s|VOTE=%.2f|FAST=%d|SLOW=%d|MOM=%d|MODE=%s|TARGET=%.2f|HORIZON=%d|SCORE=%.4f|HIT=%.4f",
                     dir > 0 ? "BUY" : "SELL", 100.0 * (dir > 0 ? wB : wS) / tot,
                     g_top[k].f, g_top[k].s, g_top[k].m, g_top[k].mode == 0 ? "TREND" : "REVERSAL",
                     g_top[k].tg, g_top[k].h, g_top[k].score, g_top[k].hit);
         PrintFormat("BF: %s vote %.0f%% (%d survivors) best f=%d s=%d m=%d %s tgt %.2f ATR hold %d score %.3f hit %.2f",
                     dir > 0 ? "BUY" : "SELL", 100 * (dir > 0 ? wB : wS) / tot, g_topN, g_top[k].f, g_top[k].s, g_top[k].m,
                     g_top[k].mode == 0 ? "trend" : "reversal", g_top[k].tg, g_top[k].h, g_top[k].score, g_top[k].hit);
         break;
        }
   g_atr = atrNow;
   return dir;
  }

double Lot(int orders)
  {
   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP), vmin = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN),
          vmax = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX), lot = InpFixedLot;
   if(step <= 0) step = 0.01;
   if(lot <= 0)
     {
      double ts = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE), tv = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_VALUE);
      if(ts <= 0 || tv <= 0 || g_atr <= 0) return vmin;
      double perLot = (InpStopATR > 0 ? InpStopATR : 6.0) * g_atr / ts * tv;
      lot = AccountInfoDouble(ACCOUNT_EQUITY) * InpRiskPct / 100 / (orders * perLot);
     }
   lot *= g_lotFactor;
   lot = MathFloor(lot / step + 1e-9) * step;
   return NormalizeDouble(MathMax(vmin, MathMin(MathMin(vmax, InpMaxLot), lot)), 2);
  }

bool MarginOk(int dir, double lots)
  {
   double px = SymbolInfoDouble(_Symbol, dir > 0 ? SYMBOL_ASK : SYMBOL_BID), mg = 0;
   if(px <= 0 || !OrderCalcMargin(dir > 0 ? ORDER_TYPE_BUY : ORDER_TYPE_SELL, _Symbol, lots, px, mg) || mg <= 0) return false;
   double eq = AccountInfoDouble(ACCOUNT_EQUITY);
   return AccountInfoDouble(ACCOUNT_MARGIN_FREE) - mg >= eq * InpMinFreeMgn / 100;
  }

bool Send(int dir, double lots, double sl, double tp)
  {
   for(int a = 0; a < 4; a++)
     {
      PrintFormat("GOLDFINCH_ORDER_ATTEMPT|SIDE=%s|SYMBOL=%s|VOLUME=%.2f|TRY=%d|PRICE=%.5f",
                  dir > 0 ? "BUY" : "SELL", _Symbol, lots, a+1, dir > 0 ? SymbolInfoDouble(_Symbol, SYMBOL_ASK) : SymbolInfoDouble(_Symbol, SYMBOL_BID));
      bool ok = (dir > 0) ? trade.Buy(lots, _Symbol, 0, sl, tp, "XAU8") : trade.Sell(lots, _Symbol, 0, sl, tp, "XAU8");
      uint rc = trade.ResultRetcode();
      if(ok && (rc == TRADE_RETCODE_DONE || rc == TRADE_RETCODE_DONE_PARTIAL) && trade.ResultDeal() > 0)
        {
         PrintFormat("GOLDFINCH_ORDER_CONFIRMED|SIDE=%s|SYMBOL=%s|VOLUME=%.2f|DEAL=%I64u|PRICE=%.5f|RETCODE=%u",
                     dir > 0 ? "BUY" : "SELL", _Symbol, trade.ResultVolume(), trade.ResultDeal(), trade.ResultPrice(), rc);
         return true;
        }
      PrintFormat("GOLDFINCH_ORDER_REJECTED|SIDE=%s|RETCODE=%u|DESCRIPTION=%s",
                  dir > 0 ? "BUY" : "SELL", rc, trade.ResultRetcodeDescription());
      if(rc == TRADE_RETCODE_REQUOTE || rc == TRADE_RETCODE_PRICE_CHANGED || rc == TRADE_RETCODE_TIMEOUT) { Sleep(250); continue; }
      PrintFormat("ORDER NOT CONFIRMED: retcode=%u (%s)", rc, trade.ResultRetcodeDescription());
      break;
     }
   return false;
  }

bool Open(int dir)
  {
   if(!TerminalInfoInteger(TERMINAL_TRADE_ALLOWED) || !MQLInfoInteger(MQL_TRADE_ALLOWED)) { Print("GOLDFINCH_ENTRY_BLOCKED|REASON=terminal_or_EA_trading_not_allowed"); g_cool = TimeCurrent() + 5; return false; }
   long spr = SymbolInfoInteger(_Symbol, SYMBOL_SPREAD);
   if(spr > InpMaxSpread) { PrintFormat("GOLDFINCH_ENTRY_BLOCKED|REASON=spread_limit|SPREAD=%d|MAX=%d", (int)spr, InpMaxSpread); g_cool = TimeCurrent() + 5; return false; }
   int req = MathMin(MathMax(1, InpOrders), InpMaxPos - Count());
   if(req <= 0) return false;
   double lots = Lot(req), sl = 0, tp = 0;
   double minDist = (double)(SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) + spr + 5) * _Point;
   double px = SymbolInfoDouble(_Symbol, dir > 0 ? SYMBOL_ASK : SYMBOL_BID);
   if(InpStopATR > 0 && g_atr > 0)
     {
      double dist = MathMax(InpStopATR * g_atr, minDist);
      sl = NormalizeDouble(dir > 0 ? px - dist : px + dist, _Digits);
     }
   if(InpUseTP && g_tg > 0 && g_atr > 0)
     {
      double dist = MathMax(g_tg * g_atr, minDist);
      tp = NormalizeDouble(dir > 0 ? px + dist : px - dist, _Digits);
     }
   int opened = 0;
   for(int k = 0; k < req; k++)
     {
      if(!MarginOk(dir, lots) || !Send(dir, lots, sl, tp)) break;   // open what the money allows, no more
      opened++;
     }
   if(opened == 0) { g_cool = TimeCurrent() + 30; return false; }
   PrintFormat("OPEN %s lots=%.2f x%d/%d sl=%.2f tp=%.2f hold=%d", dir > 0 ? "BUY" : "SELL", lots, opened, req, sl, tp, g_hold);
   return true;
  }

//+------------------------------------------------------------------+
void Engine()
  {
   RiskState();
   Manage();
   if(Count() > 0) { g_hadPos = true; return; }
   if(g_hadPos)   // flat after trading = cycle finished -> scan again immediately
     {
      g_hadPos = false; g_dir = 0; g_lastScanEnd = 0;
      double b = AccountInfoDouble(ACCOUNT_BALANCE), net = b - g_cycleBal;
      g_cycleBal = b;
      if(net < 0) g_lossCycles++; else g_lossCycles = 0;
      g_lotFactor = MathMax(0.4, 1.0 - 0.2 * g_lossCycles);
      PrintFormat("CYCLE COMPLETE: balance change %.2f, losing cycles in a row %d, lot factor %.2f", net, g_lossCycles, g_lotFactor);
      if(g_lossCycles >= MathMax(1, InpMaxLossCycles))
        {
         g_cool = TimeCurrent() + InpPauseBars * MathMax(60, PeriodSeconds(InpTF));
         g_lossCycles = 0;
         Print("Loss-cycle breaker: pausing new trades for ", InpPauseBars, " bars.");
        }
     }
   if(g_dayHalt || g_weekHalt || TimeCurrent() < g_pause || TimeCurrent() < g_cool) return;
   if(!InSession() || NewsBlocked()) return;
   if(g_lastScanEnd != 0 && GetTickCount() - g_lastScanEnd < (uint)InpRescanMs) return;

   // flat: scan (500 closed candles + the current one). No direction -> the next loop scans again.
   uint t0 = GetTickCount();
   g_why = "no rule fired on the current candle / none passed the gates";
   // Execute the opposite of the validated scanner direction:
   // scanner BUY -> place SELL; scanner SELL -> place BUY.
   int scannerDir = Scan();
   g_lastScanEnd = GetTickCount();
   g_failedScans = (scannerDir == 0) ? g_failedScans + 1 : 0;

   if(scannerDir != 0)
     {
      g_dir = -scannerDir;
      PrintFormat("GOLDFINCH_EXECUTION_DECISION|SCANNER_DIRECTION=%s|EXECUTION_DIRECTION=%s|MODE=OPPOSITE",
                  scannerDir > 0 ? "BUY" : "SELL",
                  g_dir > 0 ? "BUY" : "SELL");
     }
   else
     {
      g_dir = 0;
     }

   if(scannerDir != 0 || g_failedScans % 20 == 1)
      PrintFormat("SCAN %u ms, %I64d combinations%s -> scanner %s; execution %s%s",
                  g_lastScanEnd - t0, g_combos,
                  g_timedOut ? " (HIT TIME CAP, partial)" : "",
                  scannerDir > 0 ? "BUY" : (scannerDir < 0 ? "SELL" : "no direction, rescanning"),
                  g_dir > 0 ? "BUY" : (g_dir < 0 ? "SELL" : "none"),
                  scannerDir == 0 ? " | reason: " + g_why : "");
   if(g_dir != 0) Open(g_dir);
  }

void OnTick()  { Manage(); }     // exits react on every tick
void OnTimer() { Engine(); }
//+------------------------------------------------------------------+
