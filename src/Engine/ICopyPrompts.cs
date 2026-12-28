namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    public enum PromptAnswer
    {
        Yes,
        No,
        Cancel
    }

    /// <summary>
    /// How the engine asks questions, so that it knows nothing about the window. Each call blocks until answered.
    /// The engine never calls these with a lock held or from its worker thread.
    /// </summary>
    public interface ICopyPrompts
    {
        bool Confirm(string text, string caption);
        PromptAnswer AskYesNoCancel(string text, string caption);
        void Inform(string text);
        void Warn(string text);
    }
}
