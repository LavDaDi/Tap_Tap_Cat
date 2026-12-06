using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TapTapCat;

internal static class UiSmoke
{
    internal static void Run(string root)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    using var store = new AssistantStore(root);
                    using var http = new HttpClient();
                    var cat = new CatWindow();
                    using var hotkeys = new AssistantHotkeys(new WindowInteropHelper(cat).EnsureHandle(), () => { }, _ => { });
                    var google = new AssistantGoogle(http, store);
                    var models = new AssistantModels(http);
                    var runner = new AssistantRunner(store, models, google, TimeProvider.System, TimeZoneInfo.Local);
                    var window = new AssistantWindow(store, runner, models, google, new AssistantVoice(root), hotkeys);
                    window.Present();
                    window.UpdateLayout();
                    var prompt = (TextBox)window.FindName("Prompt");
                    prompt.Text = "поставь таймер на 30 минут";
                    ((Button)window.FindName("SendButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var jobs = store.LoadJobs();
                    if (jobs.Count != 1 || jobs[0].Status != JobStatus.Done || prompt.Text.Length != 0)
                        throw new InvalidOperationException("The WPF Send button did not execute the typed timer.");
                    window.AddDictation("проверь отчёт");
                    if (!prompt.Text.Contains("проверь отчёт") || store.LoadJobs().Count != 1)
                        throw new InvalidOperationException("Dictation must fill the editable draft without sending.");

                    window.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(window);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string image = Path.GetFullPath("obj/assistant-smoke-window.png");
                    Directory.CreateDirectory(Path.GetDirectoryName(image)!);
                    using var output = File.Create(image);
                    encoder.Save(output);
                    window.Exit();
                    cat.Close();
                    Console.WriteLine("PASS WPF chat executes a typed timer and leaves dictated text editable");
                }
                catch (Exception error) { failure = error; }
                finally { app.Shutdown(); }
            });
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException("WPF integration test failed.", failure);
    }
}
