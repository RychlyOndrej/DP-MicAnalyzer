using MicAnalyzer.Services;
using System.Windows;

namespace MicAnalyzer;

public partial class App : Application
{
    protected override void OnExit(ExitEventArgs e)
    {
        ResultCache.DeleteCacheDir();
        base.OnExit(e);
    }
}
