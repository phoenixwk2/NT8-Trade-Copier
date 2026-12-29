using System;
using System.Collections.Generic;
using System.Globalization;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    public enum CopyGroupMode
    {
        Execution = 0,
        Order     = 1
    }

    /// <summary>The name and allowed range of one numeric setting.</summary>
    public sealed class SettingLimit
    {
        public readonly string Name;
        public readonly double Min;
        public readonly double Max;

        public SettingLimit(string name, double min, double max)
        {
            Name = name;
            Min = min;
            Max = max;
        }

        public string RangeText
        {
            get { return Min.ToString(CultureInfo.InvariantCulture) + " to " + Max.ToString(CultureInfo.InvariantCulture); }
        }

        /// <summary>Returns what is wrong with the value, or null.</summary>
        public string Check(double value)
        {
            return value >= Min && value <= Max ? null : Name + " must be " + RangeText + ".";
        }
    }

    /// <summary>One Copy Group's accounts and settings. The engine works from its own copy.</summary>
    public sealed class CopyGroupSettings
    {
        public static readonly SettingLimit MultiplierLimit  = new SettingLimit("Quantity multiplier", 0.1, 10);
        public static readonly SettingLimit MaxPositionLimit = new SettingLimit("Max position per account", 1, 1000);
        public static readonly SettingLimit ThrottleLimit    = new SettingLimit("Modify throttle (ms)", 100, 5000);
        public static readonly SettingLimit IntervalLimit    = new SettingLimit("Auto-Correct interval (s)", 3, 900);
        public static readonly SettingLimit SettleLimit      = new SettingLimit("Auto-Correct settle time (s)", 1, 60);
        public static readonly SettingLimit AttemptsLimit    = new SettingLimit("Auto-Correct max attempts", 1, 5);
        public static readonly SettingLimit CooldownLimit    = new SettingLimit("Auto-Correct cooldown (s)", 10, 600);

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

        /// <summary>The Follower Target for a Master's signed net position: at least 1 contract while it has one (intentional).</summary>
        public int FollowerTarget(int masterSigned)
        {
            if (masterSigned == 0) return 0;

            int abs = Math.Abs(masterSigned);
            int q = UseQuantityMultiplier
                ? (int)Math.Round(abs * QuantityMultiplier, MidpointRounding.AwayFromZero)
                : abs;

            q = Math.Max(1, Math.Min(q, MaxPositionPerAccount));
            return Math.Sign(masterSigned) * q;
        }

        /// <summary>One line for the log.</summary>
        public string Describe()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "mode {0}, multiplier {1}, max position {2}, modify throttle {3} ms, Auto-Correct {4}, correct missed entries {5}, interval {6} s, settle {7} s, max attempts {8}, cooldown {9} s",
                Mode, UseQuantityMultiplier ? QuantityMultiplier.ToString(CultureInfo.InvariantCulture) : "off", MaxPositionPerAccount, ModifyThrottleMs,
                AutoCorrect ? "on" : "off", CorrectMissedEntries ? "on" : "off", AutoCorrectIntervalSec, AutoCorrectSettleSec, AutoCorrectMaxAttempts, AutoCorrectCooldownSec);
        }

        /// <summary>False if Order Mode would have to copy part of a contract.</summary>
        public bool MultiplierFitsMode
        {
            get
            {
                return Mode != CopyGroupMode.Order || !UseQuantityMultiplier
                       || Math.Abs(QuantityMultiplier - Math.Round(QuantityMultiplier)) <= 1e-9;
            }
        }

        /// <summary>Returns what is out of range, or null. MultiplierFitsMode is checked separately.</summary>
        public string Validate()
        {
            return MultiplierLimit.Check(QuantityMultiplier)
                ?? MaxPositionLimit.Check(MaxPositionPerAccount)
                ?? ThrottleLimit.Check(ModifyThrottleMs)
                ?? IntervalLimit.Check(AutoCorrectIntervalSec)
                ?? SettleLimit.Check(AutoCorrectSettleSec)
                ?? AttemptsLimit.Check(AutoCorrectMaxAttempts)
                ?? CooldownLimit.Check(AutoCorrectCooldownSec);
        }
    }
}
