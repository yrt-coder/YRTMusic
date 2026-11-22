# Original AAC/M4A audio proof

The first sidecar/CDP experiment used the unchanged hidden WinForms WebView2 control. It advertised AAC support but did not fetch media while the controller was hidden; its unresolved play promise is retained as failed evidence, not treated as an unsupported codec result.

`DirectControllerAudioProbe.cs` then created a native controller on a **hidden parent HWND**, set only the controller's internal `IsVisible` property to true, and enabled actual InPrivate mode. With no visible window or external website, the owned eight-second AAC/M4A advanced from native `currentTime` 0.000296 to 8 seconds and emitted its native ended event. All samples were muted. This is the basis for `src/WebAudioEngine.cs`; no production sidecar or ChromeSession change was needed.

The engine implements `IPlaybackEngine` and uses the existing packaged Core SDK and fixed runtime. The application initializes its narrowly pinned `WebAudioDependencies` before constructing the engine. A same-origin HTML response is supplied in memory through WebResourceRequested; the only network URL permitted by that private controller is the exact application-owned loopback media URL. The element never navigates a music website. It receives original M4A bytes without MP3 conversion.

The engine's autoplay argument applies only to this private, loopback-restricted environment. `PlayAsync` is the application's explicit Play action. The parent HWND remains hidden; enabling the controller's internal visibility allows the real decoder to work. JavaScript reads native currentTime, duration, seekable ranges, paused/ended states and playing events. An application timer samples those values and enforces only an opening timeout; it does not generate playback time or a simulated end.

The final component/source acceptance passed **32 checks**: native playback/duration, pause/resume/seek, stale-generation rejection, default end stop, real repeat restart and loop count, disabling repeat, stop reset, volume limits, rapid replacement, actual decoder failure and recovery, cancellation during initialization, InPrivate/hidden/muted state and runtime shutdown. Source-level terminal cleanup guards prevent a stale Stop/Fail completion from overwriting a newer track.

Run against an isolated app root containing the reviewed Components folder and a self-generated **eight-second AAC/M4A** fixture:

```powershell
& .\browser-component\audio-probe\Run-WebAudioEngineAcceptance.ps1 -AppDirectory <isolated-test-root> -OwnedFixturePath <owned-eight-second-aac.m4a> -ReportDirectory <new-report-directory>
```

The test source compiles the production WebAudioEngine and dependency loader with the same interface/snapshot model. Full application/facade acceptance against the final signed EXE remains a separate release-stage check. Reports in `runs/`, profiles, binaries and owned fixture bytes are private QA material and must not be copied to Source or the clean user package. Keep the C# sources, this README and the runner script in Source.

The final raw profile scan recorded no UTF-8/UTF-16 loopback URLs, generated player-page prefixes or owned media filenames in 232 files from the owned InPrivate profiles after the controls/cancellation test. That is a bounded observation, not a forensic-erasure guarantee. Actual InPrivate mode, no-store responses, no website navigation and no remote debugging endpoint are enforced by the implementation.
