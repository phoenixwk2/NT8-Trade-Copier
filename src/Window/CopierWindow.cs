using System;
using System.ComponentModel;
using System.Windows;
using System.Xml.Linq;
using NinjaTrader.Gui.Tools;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// The NinjaTrader window around CopierView. NinjaTrader saves and restores its size and place with the workspace,
    /// and then creates it itself, so it needs a public constructor without parameters.
    /// </summary>
    public class CopierWindow : NTWindow, IWorkspacePersistence
    {
        private CopierView view;
        private bool skipQuestions;

        public WorkspaceOptions WorkspaceOptions { get; set; }

        public CopierWindow()
        {
            Caption = "Trade Copier";
            Width = 1060;
            Height = 800;
            MinWidth = 820;
            MinHeight = 480;
            Background = Theme.Outer;
            Loaded += (s, e) =>
            {
                if (WorkspaceOptions == null)
                    WorkspaceOptions = new WorkspaceOptions("TradeCopier-" + Guid.NewGuid().ToString("N"), this);
            };
            Closing += OnClosingWindow;
            Closed += (s, e) => { if (view != null) view.Detach(); };
        }

        // The groups are the add-on's own and are not part of the workspace
        public void Restore(XDocument document, XElement element) { }
        public void Save(XDocument document, XElement element) { }

        /// <summary>Shows the add-on's groups. Call on this window's thread; only the first call counts.</summary>
        internal void Attach(CopyGroups groups)
        {
            if (view != null) return;
            view = new CopierView(groups);
            Content = view;
        }

        /// <summary>Brings the window to the front. Returns false if it is hidden, as in a workspace not shown now.</summary>
        internal bool TryActivate()
        {
            if (!IsVisible) return false;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            return true;
        }

        internal void CloseWithoutQuestions()
        {
            skipQuestions = true;
            Close();
        }

        private void OnClosingWindow(object sender, CancelEventArgs e)
        {
            // A question nobody can see, or one during NinjaTrader's own exit, would block it
            if (e.Cancel || view == null || skipQuestions || !IsVisible || Core.Globals.IsApplicationExiting
                || HostExit.IsClosingWindows()) return;
            if (view.IsAsking)
            {
                e.Cancel = true;
                return;
            }
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            e.Cancel = !view.ConfirmClose();
        }
    }
}
