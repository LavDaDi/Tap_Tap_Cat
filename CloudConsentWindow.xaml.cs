using System.Windows;
using static TapTapCat.AssistantWindow;

namespace TapTapCat;

public partial class CloudConsentWindow : Window
{
    internal CloudConsentWindow(Window owner, string sources)
    {
        Owner = owner;
        InitializeComponent();
        Title = Heading.Text = L("Передача данных", "Data sharing");
        Explanation.Text = L("Текст этих источников может быть передан OpenAI.", "Text from these sources may be sent to OpenAI.");
        Sources.Text = sources.Trim();
        CancelButton.Content = L("Отмена", "Cancel");
        ContinueButton.Content = L("Продолжить", "Continue");
    }

    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
