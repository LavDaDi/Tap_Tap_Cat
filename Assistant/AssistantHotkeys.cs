using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace TapTapCat;

internal sealed class AssistantHotkeys : IDisposable
{
    private const int ChatId = 0x5401;
    private const int VoiceId = 0x5402;
    private readonly HwndSource source;
    private readonly Action open;
    private readonly Action<int> dictate;
    private int voiceKey;
    private string? registeredChat;
    private string? registeredVoice;

    internal AssistantHotkeys(nint handle, Action open, Action<int> dictate)
    {
        source = HwndSource.FromHwnd(handle);
        this.open = open;
        this.dictate = dictate;
        source.AddHook(WindowMessage);
    }

    internal void Configure(string chat, string? voice)
    {
        if ((chat, voice) == (registeredChat, registeredVoice))
            return;
        var keys = (Chat: Parse(chat), Voice: voice is null ? default : Parse(voice));
        if (voice is not null && keys.Chat == keys.Voice)
            throw new ArgumentException("Выбери разные сочетания для чата и диктовки.");
        string? previousChat = registeredChat;
        string? previousVoice = registeredVoice;
        Unregister();
        try
        {
            Register(ChatId, keys.Chat);
            if (voice is not null)
                Register(VoiceId, keys.Voice);
            registeredChat = chat;
            registeredVoice = voice;
            voiceKey = keys.Voice.Key;
        }
        catch (Win32Exception)
        {
            Unregister();
            registeredChat = registeredVoice = null;
            try
            {
                if (previousChat is not null)
                    Configure(previousChat, previousVoice);
            }
            catch (ArgumentException) { }
            throw new ArgumentException("Одна из горячих клавиш занята. Выбери другое сочетание.");
        }
    }

    private static (uint Modifiers, int Key) Parse(string text)
    {
        KeyGesture? gesture;
        try { gesture = new KeyGestureConverter().ConvertFromInvariantString(text) as KeyGesture; }
        catch (Exception error) when (error is FormatException or NotSupportedException or ArgumentException)
        { throw new ArgumentException("Введи сочетание в формате Ctrl+Alt+Space."); }
        if (gesture is null || gesture.Modifiers == ModifierKeys.None)
            throw new ArgumentException("Укажи кнопку и модификатор, например Ctrl+Alt+Space.");
        uint modifiers = 0;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= 1;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= 2;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= 4;
        if (gesture.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= 8;
        return (modifiers, KeyInterop.VirtualKeyFromKey(gesture.Key));
    }

    private void Register(int id, (uint Modifiers, int Key) keys)
    {
        if (!RegisterHotKey(source.Handle, id, keys.Modifiers | 0x4000, (uint)keys.Key))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    private nint WindowMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && (wParam == ChatId || wParam == VoiceId))
        {
            handled = true;
            if (wParam == ChatId)
                open();
            else
                dictate(voiceKey);
        }
        return 0;
    }

    private void Unregister()
    {
        if (source.IsDisposed)
            return;
        UnregisterHotKey(source.Handle, ChatId);
        UnregisterHotKey(source.Handle, VoiceId);
    }

    internal static bool IsHeld(int key) => GetAsyncKeyState(key) < 0;

    public void Dispose()
    {
        Unregister();
        if (!source.IsDisposed)
            source.RemoveHook(WindowMessage);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint handle, int id);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
