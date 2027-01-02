using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace TapTapCat;

public partial class SettingsWindow : Window
{
    private sealed record Choice<T>(T Value, string Label);
    private enum PreviewPose { Awake, Peeking, Sleeping }
    private readonly Action<PetSettings> applySettings;
    private bool ready;
    private AccessoryPlacement bowPlacement;
    private AccessoryPlacement hatPlacement;
    private Guid? customAvatarId;
    private BitmapSource? customAvatar;
    private (Point Pointer, double Size, Vector PerPercent)? petResizeDrag;

    internal SettingsWindow(PetSettings settings, Action<PetSettings> applySettings)
    {
        this.applySettings = applySettings;
        InitializeComponent();
        SourceInitialized += (_, _) => DesktopTheme.ApplyCaption(this);
        AccessoryEditor.PlacementChanged += EditAccessoryPlacement;

        CharacterChoice.SelectedValuePath = nameof(Choice<PetCharacter>.Value);
        CharacterChoice.ItemsSource = Array.ConvertAll(Enum.GetValues<PetCharacter>(),
            character => new Choice<PetCharacter>(character, PetSettings.CharacterName(character)));
        PetName.MaxLength = PetSettings.NameMaxLength;
        SizeSlider.Minimum = PetSettings.MinSizePercent;
        SizeSlider.Maximum = PetSettings.MaxSizePercent;
        SetChoices(CoatChoice, (CatCoat.Cream, "Кремовый"), (CatCoat.Ginger, "Рыжий"), (CatCoat.Gray, "Серый"));
        SetChoices(AccessoryChoice, (CatAccessory.None, "Без аксессуара"), (CatAccessory.Bow, "Бантик"),
            (CatAccessory.Hat, "Шляпа"));
        SetChoices(EdgeChoice, (ScreenEdge.Left, "Левый"), (ScreenEdge.Right, "Правый"));
        SetChoices(SleepChoice, (30, "Через 30 секунд"), (60, "Через 1 минуту"), (180, "Через 3 минуты"),
            (300, "Через 5 минут"), (0, "Отключён"));
        SetChoices(TapsChoice, (TapSources.Both, "Клавиатура и мышь"), (TapSources.Keyboard, "Только клавиатура"),
            (TapSources.Mouse, "Только мышь"), (TapSources.None, "Отключены"));
        SetChoices(PoseChoice, (PreviewPose.Awake, "У панели задач"), (PreviewPose.Peeking, "Выглядывает"),
            (PreviewPose.Sleeping, "Спит"));
        PoseChoice.SelectedValue = PreviewPose.Awake;

        var monitors = new List<(string, string)> { ("", "Монитор активного окна") };
        foreach (var display in Native.GetDisplays())
        {
            string name = display.DeviceName;
            monitors.Add((display.Id, $"Монитор {name.Replace(@"\\.\DISPLAY", "", StringComparison.OrdinalIgnoreCase)}"));
        }
        if (settings.Monitor is string saved && !monitors.Exists(monitor => monitor.Item1 == saved))
            monitors.Add((saved, "Выбранный монитор отключён"));
        SetChoices(MonitorChoice, monitors.ToArray());
        LoadOptions(settings);
    }

    private static void SetChoices<T>(ComboBox selector, params (T Value, string Label)[] options)
    {
        selector.DisplayMemberPath = nameof(Choice<T>.Label);
        selector.SelectedValuePath = nameof(Choice<T>.Value);
        selector.ItemsSource = Array.ConvertAll(options, option => new Choice<T>(option.Value, option.Label));
    }

    private void ShowCharacterThumbnail(object sender, RoutedEventArgs e)
    {
        if (sender is not CatSprite { DataContext: Choice<PetCharacter> character } sprite)
            return;
        sprite.Visibility = character.Value == PetCharacter.Custom ? Visibility.Hidden : Visibility.Visible;
        sprite.ApplyAppearance(new PetSettings { Character = character.Value });
    }

    private void LoadOptions(PetSettings settings)
    {
        ready = false;
        bowPlacement = settings.BowPlacement;
        hatPlacement = settings.HatPlacement;
        customAvatarId = settings.CustomAvatarId;
        customAvatar = settings.CustomAvatar;
        CharacterChoice.SelectedValue = settings.Character;
        PetName.Text = settings.Name;
        SizeSlider.Value = settings.SizePercent;
        CoatChoice.SelectedValue = settings.Coat;
        AccessoryChoice.SelectedValue = settings.Accessory;
        EdgeChoice.SelectedValue = settings.Edge;
        MonitorChoice.SelectedValue = settings.Monitor ?? "";
        SleepChoice.SelectedValue = settings.SleepSeconds;
        TapsChoice.SelectedValue = settings.Taps;
        MeowAnimation.IsChecked = settings.MeowAnimation;
        MeowSound.IsChecked = settings.MeowSound;
        ready = true;
        ShowPreview();
    }

    private PetSettings ReadOptions() => new()
    {
        Character = (PetCharacter)CharacterChoice.SelectedValue,
        CustomAvatarId = customAvatarId,
        CustomAvatar = customAvatar,
        Name = PetSettings.NormalizeName(PetName.Text),
        SizePercent = (int)Math.Round(SizeSlider.Value),
        Coat = (CatCoat)CoatChoice.SelectedValue,
        Accessory = (CatAccessory)AccessoryChoice.SelectedValue,
        BowPlacement = bowPlacement,
        HatPlacement = hatPlacement,
        Edge = (ScreenEdge)EdgeChoice.SelectedValue,
        Monitor = MonitorChoice.SelectedValue as string,
        SleepSeconds = (int)SleepChoice.SelectedValue,
        Taps = (TapSources)TapsChoice.SelectedValue,
        MeowAnimation = MeowAnimation.IsChecked == true,
        MeowSound = MeowSound.IsChecked == true
    };

    private void RefreshPreview(object sender, SelectionChangedEventArgs e)
    {
        if (ready)
            ShowPreview();
    }

    private void RefreshPreviewName(object sender, TextChangedEventArgs e)
    {
        if (ready)
            PreviewName.Text = ReadOptions().DisplayName;
    }

    private void ShowPreview()
    {
        var pose = (PreviewPose)PoseChoice.SelectedValue;
        var options = ReadOptions();
        bool isCustom = options.Character == PetCharacter.Custom;
        bool needsImage = isCustom && customAvatar is null;
        CustomAvatarOptions.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        ChooseAvatarButton.Content = customAvatar is null ? "Загрузить PNG…" : "Заменить PNG…";
        RemoveAvatarButton.Visibility = customAvatar is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyAvatarPreview.Visibility = needsImage ? Visibility.Visible : Visibility.Collapsed;
        Preview.Visibility = needsImage ? Visibility.Hidden : Visibility.Visible;
        ApplyButton.IsEnabled = !needsImage;
        CoatChoice.IsEnabled = options.Character == PetCharacter.Cat;
        PreviewName.Text = options.DisplayName;
        Preview.ApplyAppearance(options);
        Preview.SetPeeking(pose == PreviewPose.Peeking, animate: false);
        Preview.SetSleeping(pose == PreviewPose.Sleeping, animate: false);
        bool hasAccessory = !needsImage && options.Accessory != CatAccessory.None;
        bool canEdit = pose == PreviewPose.Awake;
        PetResizeFrame.Visibility = !needsImage && canEdit ? Visibility.Visible : Visibility.Collapsed;
        ResizePreview();
        var placement = options.Accessory == CatAccessory.Hat ? hatPlacement : bowPlacement;
        AccessoryEditor.Attach(Preview, hasAccessory ? options.Accessory : CatAccessory.None, placement, canEdit);
        AccessoryHelp.Visibility = hasAccessory ? Visibility.Visible : Visibility.Collapsed;
        AccessoryHelp.Text = canEdit
            ? "Перетащи аксессуар. Круг поворачивает, квадрат меняет размер."
            : "Для редактирования выбери позу «У панели задач».";
        ResetPlacement.Visibility = hasAccessory ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChangePetSize(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready)
            return;

        StatusText.Text = "";
        ResizePreview();
    }

    private void ResizePreview(object sender, SizeChangedEventArgs e) => ResizePreview();

    private void ResizePreview()
    {
        if (!ready)
            return;

        double areaWidth = PreviewArea.ActualWidth;
        double areaHeight = PreviewArea.ActualHeight;
        if (areaWidth <= 24 || areaHeight <= 12)
            return;

        // Keep one zoom for the entire range so the dragged corner doesn't stop at the edge of the preview.
        double zoom = Math.Min((areaWidth - 24) / Preview.Width, (areaHeight - 12) / Preview.Height) *
            100 / PetSettings.MaxSizePercent;
        double scale = SizeSlider.Value / 100 * zoom;
        Preview.SetDisplayScale(scale);
        AccessoryEditor.RefreshHandles();

        double width = Preview.Width * scale;
        double height = Preview.Height * scale;
        double top = areaHeight - height;
        PetResizeOutline.Width = width;
        PetResizeOutline.Height = height;
        Canvas.SetLeft(PetResizeOutline, (areaWidth - width) / 2);
        Canvas.SetTop(PetResizeOutline, top);
        Canvas.SetLeft(PetResizeHandle, (areaWidth + width - PetResizeHandle.Width) / 2);
        Canvas.SetTop(PetResizeHandle, top - PetResizeHandle.Height / 2);
    }

    private void BeginPetResize(object sender, DragStartedEventArgs e)
    {
        var diagonal = new Vector(PetResizeOutline.Width / 2, -PetResizeOutline.Height);
        petResizeDrag = (Mouse.GetPosition(PreviewArea), SizeSlider.Value, diagonal / SizeSlider.Value);
    }

    private void DragPetResize(object sender, DragDeltaEventArgs e)
    {
        if (petResizeDrag is not { } drag)
            return;

        Vector movement = Mouse.GetPosition(PreviewArea) - drag.Pointer;
        SizeSlider.Value = Math.Round(drag.Size + movement * drag.PerPercent / drag.PerPercent.LengthSquared);
    }

    private void EndPetResize(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled && petResizeDrag is { } drag)
            SizeSlider.Value = drag.Size;
        petResizeDrag = null;
    }

    private void ChooseAvatar(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Изображение PNG|*.png", CheckFileExists = true };
        if (picker.ShowDialog(this) == true)
            ImportAvatar(picker.FileName);
    }

    internal void ImportAvatar(string path)
    {
        try
        {
            customAvatar = CustomAvatarImage.Load(path);
            customAvatarId = Guid.NewGuid();
            ShowPreview();
            StatusText.Text = "Изображение готово. Нажми «Применить», чтобы сохранить.";
        }
        catch (InvalidDataException error)
        {
            StatusText.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Не удалось открыть PNG. Проверь доступ к файлу.";
        }
    }

    private void RemoveAvatar(object sender, RoutedEventArgs e)
    {
        customAvatar = null;
        customAvatarId = null;
        CharacterChoice.SelectedValue = PetCharacter.Cat;
        StatusText.Text = "Нажми «Применить», чтобы удалить изображение.";
    }

    private void EditAccessoryPlacement(AccessoryPlacement placement)
    {
        if ((CatAccessory)AccessoryChoice.SelectedValue == CatAccessory.Hat)
            hatPlacement = placement;
        else
            bowPlacement = placement;
        StatusText.Text = "";
    }

    private void ResetAccessoryPlacement(object sender, RoutedEventArgs e)
    {
        var accessory = (CatAccessory)AccessoryChoice.SelectedValue;
        EditAccessoryPlacement(AccessoryPlacement.DefaultFor(accessory));
        ShowPreview();
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (!ApplyButton.IsEnabled)
            return;

        try
        {
            applySettings(ReadOptions().Normalize());
            StatusText.Text = "Настройки сохранены.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Не удалось записать настройки. Проверь доступ к папке приложения.";
        }
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        LoadOptions(new PetSettings());
        StatusText.Text = "Значения по умолчанию выбраны. Нажми «Применить», чтобы сохранить.";
    }

    private void Cancel(object sender, RoutedEventArgs e) => Close();
}
