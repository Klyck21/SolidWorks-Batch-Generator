using System;
using System.Windows.Forms;

namespace SolidWorksTemplateBatchGenerator;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 3 && args[0] == "--queue")
            Application.Run(new QueueForm(args[1], args[2], true));
        else
            Application.Run(new MainForm());
    }
}
