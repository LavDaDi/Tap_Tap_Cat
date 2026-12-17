using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace TapTapCat;

internal enum PetCharacter { Cat, Krosh, Yozhik, Nyusha, Barash, Custom }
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
    internal const int NameMaxLength = 32;
    internal const int MinSizePercent = 25;
    internal const int MaxSizePercent = 250;

    public PetCharacter Character { get; init; }
    public Guid? CustomAvatarId { get; init; }
    [JsonIgnore]
    internal BitmapSource? CustomAvatar { get; init; }
    public string Name { get; init; } = "";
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

    internal string DisplayName => Name.Length > 0 ? Name : CharacterName(Character);

    internal static string CharacterName(PetCharacter character) => character switch
    {
        PetCharacter.Krosh => "Крош",
        PetCharacter.Yozhik => "Ёжик",
        PetCharacter.Nyusha => "Нюша",
        PetCharacter.Barash => "Бараш",
        PetCharacter.Custom => "Свой персонаж",
        _ => "Котик"
    };

    internal static string NormalizeName(string? name)
    {
        string singleLine = string.Join(" ", (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (singleLine.Length <= NameMaxLength)
            return singleLine;

        int length = char.IsHighSurrogate(singleLine[NameMaxLength - 1]) ? NameMaxLength - 1 : NameMaxLength;
        return singleLine[..length].TrimEnd();
    }

    internal PetSettings Normalize() => this with
    {
        Character = Enum.IsDefined(Character) ? Character : PetCharacter.Cat,
        Name = NormalizeName(Name),
        SizePercent = Math.Clamp(SizePercent, MinSizePercent, MaxSizePercent),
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

    private PetSettings ReadSettings()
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

    internal PetSettings Load()
    {
        var settings = ReadSettings();
        if (settings.CustomAvatarId is Guid id)
        {
            try
            {
                return settings with { CustomAvatar = CustomAvatarImage.Load(AvatarPath(id)) };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                settings = settings with { CustomAvatarId = null };
            }
        }

        return settings.Character == PetCharacter.Custom ? settings with { Character = PetCharacter.Cat } : settings;
    }

    internal void Save(PetSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var previousAvatar = ReadSettings().CustomAvatarId;
        var id = settings.CustomAvatarId;
        string? avatarPath = id is Guid avatarId ? AvatarPath(avatarId) : null;
        string? stagedAvatar = avatarPath is not null && !File.Exists(avatarPath) ? avatarPath + ".tmp" : null;
        string temporary = path + ".tmp";
        bool wroteAvatar = false;
        try
        {
            if (stagedAvatar is not null)
            {
                var image = settings.CustomAvatar ?? throw new IOException("Custom avatar image is missing.");
                CustomAvatarImage.SavePng(image, stagedAvatar);
                File.Move(stagedAvatar, avatarPath!);
                wroteAvatar = true;
            }

            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (wroteAvatar)
                TryDelete(avatarPath!);
            throw;
        }
        finally
        {
            TryDelete(temporary);
            if (stagedAvatar is not null)
                TryDelete(stagedAvatar);
        }

        if (previousAvatar is Guid previous && previous != id)
            TryDelete(AvatarPath(previous));
    }

    private string AvatarPath(Guid id) => Path.Combine(Path.GetDirectoryName(path)!, $"avatar-{id:N}.png");

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
