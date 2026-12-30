using System;
using System.IO;
using System.Windows;

namespace TapTapCat;

public partial class AssistantWindow
{
    private SemanticSearchWindow? semanticSearchWindow;

    private void OpenSemanticSearch(object sender, RoutedEventArgs e)
    {
        if (semanticSearchWindow is null)
        {
            string? folder = EditablePath;
            if (folder is not null && !Directory.Exists(folder))
                folder = Path.GetDirectoryName(folder);
            semanticSearchWindow = new SemanticSearchWindow(folder) { Owner = this };
            semanticSearchWindow.Closed += (_, _) => semanticSearchWindow = null;
            semanticSearchWindow.Show();
        }
        if (semanticSearchWindow.WindowState == WindowState.Minimized)
            semanticSearchWindow.WindowState = WindowState.Normal;
        semanticSearchWindow.Activate();
    }
}
