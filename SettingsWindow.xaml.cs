using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace TapTapCat;

public partial class SettingsWindow : Window
{
    private sealed record Choice<T>(T Value, string Label);
    private enum PreviewPose { Awake, Peeking, Sleeping }
    private readonly Action<PetSettings> applySettings;
    private bool ready;
    private AccessoryPlacement bowPlacement;
    private AccessoryPlacement hatPlacement;

    internal SettingsWindow(PetSettings settings, Action<PetSettings> applySettings)
    {
        this.applySettings = applySettings;
        InitializeComponent();
        AccessoryEditor.PlacementChanged += EditAccessoryPlacement;

        SetChoices(SizeChoice, (75, "Маленький · 75%"), (100, "Обычный · 100%"), (125, "Крупный · 125%"));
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

    private void LoadOptions(PetSettings settings)
    {
        ready = false;
        bowPlacement = settings.BowPlacement;
        hatPlacement = settings.HatPlacement;
        SizeChoice.SelectedValue = settings.SizePercent;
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
        SizePercent = (int)SizeChoice.SelectedValue,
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

    private void ShowPreview()
    {
        var pose = (PreviewPose)PoseChoice.SelectedValue;
        var options = ReadOptions();
        Preview.ApplyAppearance(options);
        Preview.SetPeeking(pose == PreviewPose.Peeking, animate: false);
        Preview.SetSleeping(pose == PreviewPose.Sleeping, animate: false);
        bool hasAccessory = options.Accessory != CatAccessory.None;
        bool canEdit = pose == PreviewPose.Awake;
        var placement = options.Accessory == CatAccessory.Hat ? hatPlacement : bowPlacement;
        AccessoryEditor.Attach(Preview, options.Accessory, placement, canEdit);
        AccessoryHelp.Visibility = hasAccessory ? Visibility.Visible : Visibility.Collapsed;
        AccessoryHelp.Text = canEdit
            ? "Перетащи аксессуар. Круг поворачивает, квадрат меняет размер."
            : "Для редактирования выбери позу «У панели задач».";
        ResetPlacement.Visibility = hasAccessory ? Visibility.Visible : Visibility.Collapsed;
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
