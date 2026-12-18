using Microsoft.UI.Xaml.Media.Imaging;
using SessionRecovery.Presentation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private static string? FindHostedDocumentationTarget()
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (Env("GITHUB_ACTIONS") != "true" || Env("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Env("RUNNER_OS") != "Windows" ||
            !string.Equals(Env("GITHUB_REPOSITORY"), "Bilalmesk/session-recovery", StringComparison.OrdinalIgnoreCase) ||
            Env("GITHUB_EVENT_NAME") != "pull_request" || Env("GITHUB_HEAD_REF") != "bilalmesk/native-preview-ci" ||
            Env("SR_CAPTURE_EVENT_ACTION") != "synchronize" || Env("SR_CAPTURE_PR_NUMBER") != "11" ||
            Env("GITHUB_RUN_ATTEMPT") != "1") return null;

        var supplied = Env("SR_SYNTHETIC_DOC_IMAGES");
        var temp = Env("RUNNER_TEMP");
        if (string.IsNullOrWhiteSpace(supplied) || string.IsNullOrWhiteSpace(temp) ||
            !Path.IsPathFullyQualified(supplied) || !Path.IsPathFullyQualified(temp)) return null;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(temp));
            var expected = Path.Combine(root, "sr-native-doc-images");
            if (!string.Equals(Path.GetFullPath(supplied), expected, StringComparison.OrdinalIgnoreCase)) return null;
            const FileAttributes mask = FileAttributes.Directory | FileAttributes.ReparsePoint;
            return (File.GetAttributes(root) & mask) == FileAttributes.Directory &&
                (File.GetAttributes(expected) & mask) == FileAttributes.Directory ? expected : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return null; }
    }

    private Task CaptureOverviewForDocsAsync(CancellationToken token) =>
        CaptureDocsAsync("home.png", () =>
            _insideHome && _stage == ReviewStage.Timeline && _timeline is { Count: 4 } &&
            ReferenceEquals(Destinations.SelectedItem, HomeDestination) &&
            _home is { } home && Microsoft.UI.Xaml.Automation.AutomationProperties.GetHelpText(home.ReadinessMarker)
                .StartsWith("Synthetic render verified ", StringComparison.Ordinal), token);

    // Capture the complete fictional timeline with its selected details rail,
    // not the old two-row search example. The same hosted-only writer guards it.
    private Task CaptureStudioTimelineForDocsAsync(CancellationToken token) =>
        CaptureDocsAsync("timeline.png", () =>
            _stage == ReviewStage.Timeline && _wide && _timeline is { Count: 4 } &&
            Sessions.Items.Count == 4 && Search.Text.Length == 0 &&
            Filter == StudioFilter.All && PreviewSelectionIsCurrent(), token);

    // Test-only: capture the app-owned XAML surface with bundled samples.
    // Never use desktop, screen or window capture.
    private async Task CaptureDocsAsync(string name, Func<bool> stillCurrent, CancellationToken token)
    {
        if (_docsImageDirectory is null || token.IsCancellationRequested || !stillCurrent()) return;
        string target = Path.Combine(_docsImageDirectory, name);
        if (File.Exists(target)) return;
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(200 + 100 * attempt, token);
                if (!stillCurrent()) return;
                Surface.UpdateLayout();
                var image = new RenderTargetBitmap();
                await image.RenderAsync(Surface);
                if (token.IsCancellationRequested || !stillCurrent()) return;
                int width = image.PixelWidth, height = image.PixelHeight;
                var buffer = await image.GetPixelsAsync();
                if (width < 800 || height < 500 || width > 1600 || height > 1200 ||
                    buffer.Length != (long)width * height * 4)
                    continue;

                using var pixels = DataReader.FromBuffer(buffer);
                var bgra = new byte[(int)buffer.Length];
                pixels.ReadBytes(bgra);
                int opaque = 0, transitions = 0;
                uint last = 0;
                for (int i = 0; i < bgra.Length; i += 4)
                {
                    if (bgra[i + 3] < 240) continue;
                    var color = (uint)(bgra[i] | bgra[i + 1] << 8 | bgra[i + 2] << 16);
                    if (opaque != 0 && last != color) transitions++;
                    opaque++;
                    last = color;
                }
                if (opaque < width * height * 9 / 10 || transitions < 1000)
                {
                    SyntheticStartupDiagnostics.Mark($"documentation probe size={width}x{height} opaque={opaque} transitions={transitions}");
                    continue;
                }

                using var stream = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    (uint)width, (uint)height, 96, 96, bgra);
                await encoder.FlushAsync();
                if (stream.Size is 0 or > 4 * 1024 * 1024) continue;
                stream.Seek(0);
                using var encoded = new DataReader(stream);
                uint read = await encoded.LoadAsync((uint)stream.Size);
                if (read != stream.Size || token.IsCancellationRequested || !stillCurrent()) return;
                var bytes = new byte[read];
                encoded.ReadBytes(bytes);
                if (File.Exists(target)) return;
                // Never replace an existing PNG or expose a half-written file.
                string temporary = target + ".tmp";
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    output.Write(bytes);
                File.Move(temporary, target);
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or IOException)
        {
            SyntheticStartupDiagnostics.Mark($"documentation surface capture failed: {ex.GetType().Name}");
            return;
        }
        SyntheticStartupDiagnostics.Mark("documentation surface capture did not become nonblank");
    }
}
