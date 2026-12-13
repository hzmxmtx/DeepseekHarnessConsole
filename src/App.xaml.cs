using System.Windows;

namespace PCL;

public partial class App
{
    readonly Desktop desktop;
    public App() : this(Desktop.Windows()) { }
    internal App(Desktop desktop) => this.desktop = desktop;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        new FormMain(desktop).Show();
    }
}
