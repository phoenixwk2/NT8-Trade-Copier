namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    public enum LogKind
    {
        Info,
        /// <summary>Only written while debug is on.</summary>
        Debug,
        /// <summary>Also shown in NinjaTrader's Log tab, as is Error.</summary>
        Warning,
        Error
    }

    /// <summary>Where the engine writes its log. Both members must return at once and be safe from any thread, because the
    /// engine uses them with its bookkeeping lock held.</summary>
    public interface ICopyLog
    {
        /// <summary>Ask before building the text of a Debug line, so that it costs nothing while debug is off.</summary>
        bool DebugOn { get; }
        void Write(LogKind kind, string text);
    }
}
