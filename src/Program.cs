using System;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace KeyHoldMacro;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        L.Initialize(L.PreferencePath, CultureInfo.CurrentUICulture.Name);
        using var mutex = new Mutex(true, @"Local\KeyHoldMacro-76D6DF29", out bool created);
        if (!created)
        {
            MessageBox.Show(L.T("程序已在运行，请双击托盘图标打开。"), "KeyHold");
            return;
        }
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            using var context = new KeyHoldContext();
            Application.ThreadException += (_, e) =>
            {
                context.Window?.EmergencyStop();
                MessageBox.Show(L.T("已请求停止宏。\r\n") + e.Exception.Message, L.T("程序错误"));
            };
            Application.Run(context);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.ToString(), L.T("KeyHold 启动失败"));
        }
    }
}
