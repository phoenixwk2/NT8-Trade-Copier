using System.Collections.Generic;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    public enum CopyGroupMode
    {
        Execution = 0,
        Order     = 1
    }

    /// <summary>One Copy Group's accounts and settings. The engine works from its own copy.</summary>
    public sealed class CopyGroupSettings
    {
        public string Name = "Copy Group";
        public string MasterAccount = string.Empty;
        public List<string> FollowerAccounts = new List<string>();

        public CopyGroupMode Mode = CopyGroupMode.Execution;
        public bool UseQuantityMultiplier;
        public double QuantityMultiplier = 1.0;
        public int MaxPositionPerAccount = 10;
        public int ModifyThrottleMs = 250;

        public bool AutoCorrect;
        public bool CorrectMissedEntries;
        public int AutoCorrectIntervalSec = 10;
        public int AutoCorrectSettleSec = 3;
        public int AutoCorrectMaxAttempts = 2;
        public int AutoCorrectCooldownSec = 60;

        public CopyGroupSettings Clone()
        {
            CopyGroupSettings c = (CopyGroupSettings)MemberwiseClone();
            c.FollowerAccounts = new List<string>(FollowerAccounts);
            return c;
        }

        /// <summary>Returns what is out of range, or null. The engine checks the Order Mode multiplier rule itself.</summary>
        public string Validate()
        {
            if (!(QuantityMultiplier >= 0.1 && QuantityMultiplier <= 10.0)) return "Quantity multiplier must be 0.1 to 10.";
            return Range("Max position per account", MaxPositionPerAccount, 1, 1000)
                ?? Range("Modify throttle (ms)", ModifyThrottleMs, 100, 5000)
                ?? Range("Auto-Correct interval (s)", AutoCorrectIntervalSec, 3, 900)
                ?? Range("Auto-Correct settle time (s)", AutoCorrectSettleSec, 1, 60)
                ?? Range("Auto-Correct max attempts", AutoCorrectMaxAttempts, 1, 5)
                ?? Range("Auto-Correct cooldown (s)", AutoCorrectCooldownSec, 10, 600);
        }

        private static string Range(string name, int value, int min, int max)
        {
            return value < min || value > max ? name + " must be " + min + " to " + max + "." : null;
        }
    }
}
