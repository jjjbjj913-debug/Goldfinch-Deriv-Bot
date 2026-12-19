using cAlgo.API;

namespace cAlgo.Robots
{
    // Initial cloud-compatible integration shell. No trading is implemented yet.
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldfinchXAUUSD : Robot
    {
        [Parameter("Enable trading (keep false during development)", DefaultValue = false)]
        public bool EnableTrading { get; set; }

        [Parameter("Required symbol", DefaultValue = "XAUUSD")]
        public string RequiredSymbol { get; set; }

        [Parameter("Max open positions", DefaultValue = 1, MinValue = 1, MaxValue = 1)]
        public int MaxOpenPositions { get; set; }

        [Parameter("Stop after consecutive losses", DefaultValue = 3, MinValue = 1, MaxValue = 3)]
        public int MaxConsecutiveLosses { get; set; }

        protected override void OnStart()
        {
            if (!string.Equals(SymbolName, RequiredSymbol, StringComparison.OrdinalIgnoreCase))
            {
                Print("GOLDFINCH BLOCKED: wrong symbol. Attached={0}; required={1}", SymbolName, RequiredSymbol);
                Stop();
                return;
            }

            if (Account.IsLive)
            {
                Print("GOLDFINCH BLOCKED: live accounts are not permitted.");
                Stop();
                return;
            }

            Print("GOLDFINCH XAUUSD CLOUD SHELL READY | DEMO ONLY | tradingEnabled={0}", EnableTrading);
            Print("No orders will be submitted by this initial build. Rolling-v8 CFD port is pending validation.");
        }

        protected override void OnBar()
        {
            // Deliberately no execution in this initial integration scaffold.
        }
    }
}
