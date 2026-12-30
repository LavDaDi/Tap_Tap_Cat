using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TapTapCat;

public partial class AssistantWindow
{
    private static readonly Geometry FolderApprovalIcon = Geometry.Parse("M 1,4 H 7 L 9,6 H 17 V 15 H 1 Z");
    private static readonly Geometry ActionApprovalIcon = Geometry.Parse("M 9,1 L 16,4 V 9 Q 16,13 9,16 Q 2,13 2,9 V 4 Z M 6,8 L 8,10 L 12,6");
    public static readonly DependencyProperty MessageAvatarProperty = DependencyProperty.Register(
        nameof(MessageAvatar), typeof(ImageSource), typeof(AssistantWindow));
    public ImageSource? MessageAvatar => (ImageSource?)GetValue(MessageAvatarProperty);

    private void UpdateMessageAvatar(PetSettings appearance)
    {
        var sprite = new CatSprite();
        sprite.ApplyAppearance(appearance with { Edge = ScreenEdge.Right });
        var size = new Size(sprite.Width, sprite.Height);
        sprite.Measure(size);
        sprite.Arrange(new Rect(size));
        sprite.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(sprite);
        bitmap.Freeze();
        SetValue(MessageAvatarProperty, bitmap);
    }

    private TransferDetails? CurrentTransfer =>
        selected is { LastTransfer: { } transfer } job &&
        transfer.RequestIndex == job.Turns.FindLastIndex(turn => turn.Role == "user") ? transfer : null;

    internal static string DescribeJobStatus(JobStatus status) => status switch
    {
        JobStatus.Working => L("В работе…", "Working…"),
        JobStatus.Queued => L("В очереди", "Queued"),
        JobStatus.Waiting => L("Ждёт ответа", "Waiting for input"),
        JobStatus.Approval => L("Ожидает подтверждения", "Awaiting confirmation"),
        JobStatus.Done => L("Готово", "Done"),
        JobStatus.Stopped or JobStatus.Cancelled => L("Остановлено", "Stopped"),
        JobStatus.Paused => L("На паузе. Прогресс сохранён.", "Paused. Progress saved."),
        JobStatus.Uncertain => L("Проверь результат действия перед новым поручением", "Check the outcome before retrying"),
        _ => L("Ошибка", "Failed")
    };

    private void InitializeAssistantLayout()
    {
        AssistantSubtitle.Text = L("Помощник", "Assistant");
        SettingsLabel.Text = L("Настройки", "Settings");
        LabelIcon(SetupButton, SettingsLabel.Text);
        LabelIcon(ExpandButton, L("Развернуть чат", "Expand chat"));
        ConnectionsLabel.Text = L("Модели и подключения", "Models and connections");
        PetSettingsLabel.Text = L("Питомец", "Pet");
        PetSettingsSubtitle.Text = L("Внешний вид и предпросмотр", "Appearance and preview");
        PetSettingsItem.IsEnabled = openPetSettings is not null;
        AppearanceLabel.Text = L("Оформление", "Appearance");
        AutomationProperties.SetName(ConnectionsItem, ConnectionsLabel.Text);
        AutomationProperties.SetName(PetSettingsItem, PetSettingsLabel.Text);
        RefreshThemeButton();

        TransferFromLabel.Text = L("Откуда", "From");
        TransferToLabel.Text = L("Куда", "To");
        TransferDetailsHeading.Text = L("Детали поручения", "Task details");
        TransferFilesTab.Content = L("Файлы", "Files");
        TransferJournalTab.Content = L("Журнал", "Log");
        TransferContentsLabel.Text = L("Содержимое операции", "Items in this transfer");
        TransferParametersLabel.Text = L("Параметры операции", "Transfer settings");
        TransferActionLabel.Text = L("Действие", "Action");
        TransferTargetLabel.Text = L("Назначение", "Destination");
        TransferConflictLabel.Text = L("При совпадении имён", "On name conflict");
        TransferConflictText.Text = L("Остановить", "Stop");
    }

    private void RefreshThemeButton()
    {
        string action = darkTheme ? L("Включить светлую тему", "Switch to light theme")
            : L("Включить тёмную тему", "Switch to dark theme");
        ThemeLabel.Text = action;
        AutomationProperties.SetName(ThemeButton, action);
    }

    private void RefreshStatusBadge(bool busy)
    {
        bool reviewEdits = !busy && (FilePreviewPanel.Visibility == Visibility.Visible ||
            ProjectPreviewPanel.Visibility == Visibility.Visible);
        var (background, foreground) = (reviewEdits ? JobStatus.Approval : selected?.Status) switch
        {
            JobStatus.Approval or JobStatus.Uncertain => ("Warning", "WarningInk"),
            JobStatus.Done => ("Tint", "Plum"),
            JobStatus.Failed => ("DiffRemoved", "DiffRemovedInk"),
            _ => ("Surface", "Muted")
        };
        StatusBadge.SetResourceReference(Border.BackgroundProperty, background);
        State.SetResourceReference(TextElement.ForegroundProperty, foreground);
    }

    private void RefreshTransferPresentation()
    {
        var transfer = CurrentTransfer;
        bool isTransferApproval = transfer is not null && shownApproval?.Name == TransferToolName;
        bool singleRoute = isTransferApproval && transfer!.Count == 1;
        string action = transfer?.Move == true ? L("Перенос", "Move") : L("Копирование", "Copy");
        ApprovalHeading.Text = isTransferApproval ? action : L("Подтверждение действия", "Confirm action");
        ApprovalIcon.Data = isTransferApproval ? FolderApprovalIcon : ActionApprovalIcon;
        ApprovalScope.Visibility = singleRoute ? Visibility.Visible : Visibility.Collapsed;
        TransferRoute.Visibility = singleRoute ? Visibility.Visible : Visibility.Collapsed;
        ApprovalText.Visibility = singleRoute ? Visibility.Collapsed : Visibility.Visible;
        if (singleRoute)
        {
            ApprovalScope.Text = System.IO.Path.GetFileName(transfer!.Source);
            TransferSourceText.Text = transfer.Source;
            TransferDestinationText.Text = transfer.Destination;
        }

        if (!ReferenceEquals(TransferEntries.ItemsSource, transfer?.Rows))
        {
            TransferEntries.ItemsSource = transfer?.Rows;
            TransferFilesTab.IsChecked = true;
        }
        if (transfer is null || selected is not { } job)
            return;

        TransferActionText.Text = action;
        TransferTargetText.Text = transfer.DestinationFolder;
        TransferOmitted.Visibility = transfer.Omitted == 0 ? Visibility.Collapsed : Visibility.Visible;
        TransferOmitted.Text = L($"Ещё позиций: {transfer.Omitted}", $"More items: {transfer.Omitted}");
        TransferJournalStatus.Text = State.Text;
        TransferJournal.ItemsSource = job.Steps.Where((_, index) =>
            job.StepRequests.TryGetValue(index, out int request) && request == transfer.RequestIndex).ToArray();
    }
}
