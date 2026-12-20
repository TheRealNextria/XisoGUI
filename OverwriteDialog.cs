using System;
using System.Drawing;
using System.Windows.Forms;

namespace XisoGUI
{
    public enum OverwriteChoice { Overwrite, OverwriteAll, Skip, SkipAll, Stop }

    /// <summary>Asks what to do when the destination folder already exists.</summary>
    public sealed class OverwriteDialog : Form
    {
        public OverwriteChoice Choice { get; private set; } = OverwriteChoice.Stop;

        private OverwriteDialog(string target)
        {
            Text = "Destination exists";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(12);
            Font = SystemFonts.MessageBoxFont ?? Font;

            var layout = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Dock = DockStyle.Fill
            };

            var label = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(560, 0),
                Text = "The destination folder already exists:\n\n" + target +
                       "\n\nOverwrite deletes the existing folder and extracts again.",
                Margin = new Padding(0, 0, 0, 12)
            };

            var buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0)
            };

            Button Add(string text, OverwriteChoice choice)
            {
                var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(90, 28) };
                b.Click += (_, __) => { Choice = choice; DialogResult = DialogResult.OK; Close(); };
                buttons.Controls.Add(b);
                return b;
            }

            Add("Overwrite", OverwriteChoice.Overwrite);
            Add("Overwrite all", OverwriteChoice.OverwriteAll);
            var skip = Add("Skip", OverwriteChoice.Skip);
            Add("Skip all", OverwriteChoice.SkipAll);
            var stop = Add("Stop", OverwriteChoice.Stop);

            layout.Controls.Add(label);
            layout.Controls.Add(buttons);
            Controls.Add(layout);

            AcceptButton = skip;   // Enter = Skip (safe default, as before)
            CancelButton = stop;   // Esc / close = Stop the run
            Shown += (_, __) => skip.Focus();
        }

        public static OverwriteChoice Ask(IWin32Window owner, string target)
        {
            using var dlg = new OverwriteDialog(target);
            dlg.ShowDialog(owner);
            return dlg.Choice;
        }
    }
}
