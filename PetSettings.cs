using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TapTapCat;

internal enum CatCoat { Cream, Ginger, Gray }
internal enum CatAccessory { None, Bow, Hat }
internal enum ScreenEdge { Right, Left }

[Flags]
internal enum TapSources { None = 0, Keyboard = 1, Mouse = 2, Both = Keyboard | Mouse }

internal readonly record struct AccessoryPlacement(double X, double Y, double Angle, double Scale)
{
    internal static AccessoryPlacement DefaultFor(CatAccessory accessory) =>
        accessory == CatAccessory.Hat ? new(73, 42, 0, 1) : new(60, 56, 0, 1);

    internal AccessoryPlacement Normalize(CatAccessory accessory)
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Angle) || !double.IsFinite(Scale) || Scale <= 0)
            return DefaultFor(accessory);

        return new(Math.Clamp(X, 16, 168), Math.Clamp(Y, 14, 122), Math.IEEERemainder(Angle, 360),
            Math.Clamp(Scale, 0.25, 3));
    }
}

internal sealed record PetSettings
{
    public int SizePercent { get; init; } = 100;
    public CatCoat Coat { get; init; } = CatCoat.Cream;
    public CatAccessory Accessory { get; init; }
    public AccessoryPlacement BowPlacement { get; init; } = AccessoryPlacement.DefaultFor(CatAccessory.Bow);
    public AccessoryPlacement HatPlacement { get; init; } = AccessoryPlacement.DefaultFor(CatAccessory.Hat);
    public ScreenEdge Edge { get; init; } = ScreenEdge.Right;
    public string? Monitor { get; init; }
    public int SleepSeconds { get; init; } = 30;
    public TapSources Taps { get; init; } = TapSources.Both;
    public bool MeowAnimation { get; init; } = true;
    public bool MeowSound { get; init; } = true;

    internal PetSettings Normalize() => this with
    {
        SizePercent = SizePercent is 75 or 100 or 125 ? SizePercent : 100,
        Coat = Enum.IsDefined(Coat) ? Coat : CatCoat.Cream,
        Accessory = Enum.IsDefined(Accessory) ? Accessory : CatAccessory.None,
        BowPlacement = BowPlacement.Normalize(CatAccessory.Bow),
        HatPlacement = HatPlacement.Normalize(CatAccessory.Hat),
        Edge = Enum.IsDefined(Edge) ? Edge : ScreenEdge.Right,
        Monitor = string.IsNullOrWhiteSpace(Monitor) ? null : Monitor,
        SleepSeconds = SleepSeconds is 0 or 30 or 60 or 180 or 300 ? SleepSeconds : 30,
        Taps = Enum.IsDefined(Taps) ? Taps : TapSources.Both
    };
}

internal sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static SettingsStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TapTapCat", "settings.json"));

    internal PetSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<PetSettings>(File.ReadAllText(path), JsonOptions)?.Normalize() ?? new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    internal void Save(PetSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporary, path, overwrite: true);
    }
}
