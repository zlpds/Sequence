using Sequence.App.Services;

internal static class CrashChecks
{
    public static void Run()
    {
        Directory.CreateDirectory(CrashReporter.Folder);
        foreach (string Old in Directory.GetFiles(CrashReporter.Folder))
        {
            File.Delete(Old);
        }

        Check(CrashReporter.Leftover(DateTime.UtcNow) is null, "A first launch shouldn't offer a crash report");
        Check(CrashReporter.Leftover(DateTime.UtcNow) is null, "A session that ended without an error shouldn't offer a crash report");
        CrashReporter.Note("Added clip at 0:09");
        string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        CrashReporter.Write(Thrown(new InvalidOperationException($"Collection was modified while reading {Home}\\Videos\\clip.mp4")), "crash", "Sequence closed because of this error.");
        string? Found = CrashReporter.Leftover(DateTime.UtcNow);
        Check(Found?.Contains("Collection was modified") == true && Found.Contains("Added clip at 0:09") && Found.Contains(nameof(Thrown)),
            $"A crash in the last session should be offered with its stack and recent actions, got {Found}");
        Check(CrashReporter.Leftover(DateTime.UtcNow) is null, "A crash should only be offered once");

        (string Title, string Body) = CrashReporter.Report(Found!, "Dragging a clip in", true);
        Check(Title.StartsWith("Crash: System.InvalidOperationException: Collection was modified", StringComparison.Ordinal), $"The report title should name the error, got {Title}");
        Check(!Body.Contains(Home, StringComparison.OrdinalIgnoreCase) && !$"{Title}{Body}".Contains($"\\{Environment.UserName}\\", StringComparison.OrdinalIgnoreCase) && Body.Contains("%USERPROFILE%"),
            "Reports shouldn't include the user's name or home folder");
        Check(Body.Contains("Dragging a clip in") && Body.Contains("- Processor: ") && Body.Contains("- Graphics: ") && Body.Contains("- Memory: "), $"Reports should carry the comment and hardware, got {Body}");
        Check(!CrashReporter.Report(Found!, "", false).Body.Contains("- Processor: "), "Hardware should stay out when it's unticked");
        string Url = CrashReporter.IssueUrl(Title, new string('x', 50_000));
        Check(Url.Length < 8000 && Url.Contains("template=crash.yml"), $"The GitHub fallback link should stay short enough to open, it's {Url.Length} characters");

        Check(PlaybackTuner.Pick(100, true) == ("Auto", false) && PlaybackTuner.Pick(40, true) == ("Auto", true) && PlaybackTuner.Pick(20, true) == ("Half", true)
            && PlaybackTuner.Pick(5, true) == ("Quarter", true) && PlaybackTuner.Pick(100, false) == ("Quarter", true) && PlaybackTuner.Pick(double.NaN, true) == ("Auto", false),
            "The playback test should lower preview quality as decoding gets slower");
    }

    private static Exception Thrown(Exception Error)
    {
        try
        {
            throw Error;
        }
        catch (Exception Caught)
        {
            return Caught;
        }
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
