using System;
using System.Threading.Tasks;
using System.Windows;

namespace StageView.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--selftest")
        {
            int code = 3;
            var t = new System.Threading.Thread(() => code = SelfTest.RunAsync(args[1], args[2]).GetAwaiter().GetResult());
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start(); t.Join();
            return code;
        }
        if (args.Length == 2 && args[0] == "--uitest") return UiTest.Run(args[1]);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { MessageBox.Show(e.Exception.Message, "StageView"); e.Handled = true; };
        new ControlWindow().Show();
        return app.Run();
    }
}
