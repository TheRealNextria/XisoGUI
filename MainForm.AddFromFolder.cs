using System;
using System.Windows.Forms;

namespace XisoGUI
{
    public partial class MainForm : Form
    {
        private void btnAddFolder_Click(object sender, EventArgs e)
        {
            using var fbd = new FolderBrowserDialog { Description = "" };
            if (fbd.ShowDialog(this) == DialogResult.OK)
                AddPaths(new[] { fbd.SelectedPath }); // searches subfolders for .iso / .xiso
        }
    }
}
