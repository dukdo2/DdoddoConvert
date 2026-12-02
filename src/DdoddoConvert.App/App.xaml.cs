using System.IO;
using System.Windows;
using DdoddoConvert.Core;
using DdoddoConvert.Core.Engines;

namespace DdoddoConvert.App;

public partial class App : Application
{
    public static string StateFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DdoddoConvert");

    protected override void OnStartup(StartupEventArgs e)
    {
        ErrorLog.Folder = Path.Combine(StateFolder, "logs");
        // Anything not handled elsewhere: write it down and keep the program open where possible.
        DispatcherUnhandledException += (_, args) =>
        {
            ErrorLog.Write("처리하지 못한 오류 (화면)", args.Exception);
            MessageBox.Show("예상하지 못한 오류가 났습니다. 같은 일이 반복되면 [정보] → [문제 신고]로 알려 주세요.\n\n" + args.Exception.Message,
                "또또파일변환기", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ErrorLog.Write("처리하지 못한 오류 (종료)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLog.Write("처리하지 못한 오류 (작업)", args.Exception);
            args.SetObserved();
        };
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Never leave a hidden Word/Excel/PowerPoint behind.
        OfficeEngine.Shutdown();
        base.OnExit(e);
    }
}
