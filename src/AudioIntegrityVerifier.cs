// YRT-GPT. Whole local audio demux/decode verification using an already-verified ffprobe.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace YrtMusic
{
    public sealed class AudioIntegrityResult
    {
        public double MeasuredDurationSeconds { get; internal set; }
        public long PacketCount { get; internal set; }
        public long DecodedFrameCount { get; internal set; }
        public bool SourceDurationCompared { get; internal set; }
    }

    public static class AudioIntegrityVerifier
    {
        private const int MaximumLineCharacters = 4096;
        private const int MaximumErrorCharacters = 8192;
        private const int VerificationTimeoutMilliseconds = 120000;
        private const string VerificationFailure = "The audio file could not be fully decoded and verified. Download it again.";

        public static Task<AudioIntegrityResult> VerifyAsync(string filePath, string verifiedFfprobeExecutable,
            double expectedDurationSeconds, CancellationToken token)
        { return VerifyCoreAsync(filePath, verifiedFfprobeExecutable, expectedDurationSeconds, token, VerificationTimeoutMilliseconds); }

        private static async Task<AudioIntegrityResult> VerifyCoreAsync(string filePath, string verifiedFfprobeExecutable,
            double expectedDurationSeconds, CancellationToken token, int timeoutMilliseconds)
        {
            token.ThrowIfCancellationRequested();
            if (Double.IsNaN(expectedDurationSeconds) || Double.IsInfinity(expectedDurationSeconds) || expectedDurationSeconds < 0) throw new ArgumentOutOfRangeException("expectedDurationSeconds");
            if (timeoutMilliseconds <= 0 || timeoutMilliseconds > VerificationTimeoutMilliseconds) throw new ArgumentOutOfRangeException("timeoutMilliseconds");
            string input = LocalPath(filePath, "filePath"), tool = LocalPath(verifiedFfprobeExecutable, "verifiedFfprobeExecutable");
            if (!String.Equals(Path.GetExtension(tool), ".exe", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A verified local ffprobe executable is required.", "verifiedFfprobeExecutable");
            // Read sharing permits the owned demuxer to read the same immutable file,
            // while preventing replacement/write/delete during this verification.
            using (FileStream audioGuard = OpenLocal(input))
            using (FileStream toolGuard = OpenLocal(tool))
            {
                input = FinalLocalPath(audioGuard.SafeFileHandle); tool = FinalLocalPath(toolGuard.SafeFileHandle);
                if (audioGuard.Length <= 0) throw new InvalidDataException("The downloaded audio file is empty.");
                string format = DetectFormat(audioGuard);
                string[] arguments = { "-hide_banner", "-v", "error", "-protocol_whitelist", "file,pipe", "-f", format,
                    "-i", input, "-select_streams", "a:0", "-show_packets", "-show_frames", "-show_streams",
                    "-show_entries", "packet=pts_time,duration_time:frame=media_type:stream=duration:stream_tags=:stream_disposition=:stream_side_data=", "-of", "compact=p=1:nk=0" };
                token.ThrowIfCancellationRequested();
                using (OwnedProbe probe = new OwnedProbe(tool, arguments))
                using (CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    lifetime.CancelAfter(timeoutMilliseconds);
                    using (lifetime.Token.Register(probe.Kill))
                    {
                        PacketTimeline timeline = new PacketTimeline { CompareStreamDuration = format != "aac" }; ErrorState errors = new ErrorState();
                        Task output = ReadOutputAsync(probe.Process.StandardOutput, timeline);
                        Task stderr = ReadErrorsAsync(probe.Process.StandardError, errors);
                        KillOnFault(output, probe); KillOnFault(stderr, probe);
                        Task exit = Task.Run(delegate { probe.Process.WaitForExit(); });
                        Task all = Task.WhenAll(output, stderr, exit);
                        Task cancelled = Task.Delay(Timeout.Infinite, lifetime.Token);
                        try
                        {
                            if (await Task.WhenAny(all, cancelled).ConfigureAwait(false) != all)
                            {
                                probe.Kill(); await DrainAfterKillAsync(all).ConfigureAwait(false);
                                token.ThrowIfCancellationRequested();
                                throw new TimeoutException("The audio verification timed out.");
                            }
                            try { await all.ConfigureAwait(false); }
                            catch
                            {
                                token.ThrowIfCancellationRequested();
                                if (lifetime.IsCancellationRequested) throw new TimeoutException("The audio verification timed out.");
                                throw new InvalidDataException(VerificationFailure);
                            }
                            token.ThrowIfCancellationRequested();
                            if (lifetime.IsCancellationRequested) throw new TimeoutException("The audio verification timed out.");
                            if (probe.Process.ExitCode != 0 || errors.HasError) throw new InvalidDataException(VerificationFailure);
                            AudioIntegrityResult result = timeline.Result();
                            if (expectedDurationSeconds > 0)
                            {
                                if (result.MeasuredDurationSeconds < Math.Max(0, expectedDurationSeconds - 1.0) || result.MeasuredDurationSeconds > expectedDurationSeconds + 2.0)
                                    throw new InvalidDataException("The downloaded audio duration does not match the source. Download the complete song again.");
                                result.SourceDurationCompared = true;
                            }
                            return result;
                        }
                        finally { probe.Kill(); }
                    }
                }
            }
        }

        private static string LocalPath(string value, string parameter)
        {
            if (String.IsNullOrWhiteSpace(value) || value.IndexOf("://", StringComparison.Ordinal) >= 0 || value.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("A local file path is required.", parameter);
            try
            {
                string full = Path.GetFullPath(value);
                if (full.Length < 3 || full[1] != ':' || full.IndexOf(':', 2) >= 0 || new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network) throw new ArgumentException();
                return full;
            }
            catch { throw new ArgumentException("A local file path is required.", parameter); }
        }
        private static FileStream OpenLocal(string path)
        {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
            catch { throw new IOException("The local verification file could not be opened."); }
        }
        private static string FinalLocalPath(SafeFileHandle handle)
        {
            StringBuilder buffer = new StringBuilder(32768);
            uint count = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (count == 0 || count >= buffer.Capacity) throw new IOException("The local verification file could not be resolved.");
            string path = buffer.ToString();
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) throw new IOException("Verification requires a local file, not a network share.");
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            return LocalPath(path, "filePath");
        }
        private static string DetectFormat(FileStream input)
        {
            byte[] prefix = new byte[16]; int count = input.Read(prefix, 0, prefix.Length); input.Position = 0;
            int id3 = AudioMetadata.Id3PrefixLength(prefix, count);
            if (id3 != 0)
            {
                if (id3 >= input.Length - 3) throw new InvalidDataException("The tagged audio contains no complete recording.");
                input.Position = id3; count = input.Read(prefix, 0, prefix.Length); input.Position = 0;
            }
            if (count >= 12 && prefix[4] == 'f' && prefix[5] == 't' && prefix[6] == 'y' && prefix[7] == 'p') return "mov";
            if (count >= 4 && prefix[0] == 'f' && prefix[1] == 'L' && prefix[2] == 'a' && prefix[3] == 'C') return "flac";
            if (count >= 12 && ((prefix[0] == 'R' && prefix[1] == 'I' && prefix[2] == 'F' && prefix[3] == 'F') || (prefix[0] == 'R' && prefix[1] == 'F' && prefix[2] == '6' && prefix[3] == '4')) && prefix[8] == 'W' && prefix[9] == 'A' && prefix[10] == 'V' && prefix[11] == 'E') return "wav";
            if (count >= 4 && prefix[0] == 'O' && prefix[1] == 'g' && prefix[2] == 'g' && prefix[3] == 'S') return "ogg";
            if (count >= 4 && prefix[0] == 255 && (prefix[1] & 246) == 240) return "aac";
            if (count >= 4 && prefix[0] == 255 && (prefix[1] & 224) == 224 && ((prefix[1] >> 3) & 3) != 1 && ((prefix[1] >> 1) & 3) == 1 && (prefix[2] >> 4) > 0 && (prefix[2] >> 4) < 15) return "mp3";
            throw new InvalidDataException("The downloaded file is not supported audio.");
        }

        private static async Task ReadOutputAsync(StreamReader input, PacketTimeline timeline)
        {
            char[] buffer = new char[2048]; StringBuilder line = new StringBuilder();
            for (;;)
            {
                int count = await input.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false); if (count == 0) break;
                for (int index = 0; index < count; index++)
                {
                    char value = buffer[index];
                    if (value == '\n') { if (line.Length > 0) timeline.Accept(line.ToString()); line.Clear(); }
                    else if (value != '\r') { if (line.Length >= MaximumLineCharacters) throw new InvalidDataException(VerificationFailure); line.Append(value); }
                }
            }
            if (line.Length > 0) timeline.Accept(line.ToString());
        }
        private sealed class ErrorState { internal bool HasError; }
        private static async Task ReadErrorsAsync(StreamReader input, ErrorState errors)
        {
            char[] buffer = new char[1024]; int total = 0;
            for (;;)
            {
                int count = await input.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false); if (count == 0) break;
                total += count; for (int index = 0; index < count; index++) if (!Char.IsWhiteSpace(buffer[index])) errors.HasError = true;
                if (total > MaximumErrorCharacters) throw new InvalidDataException(VerificationFailure);
            }
        }
        private static void KillOnFault(Task task, OwnedProbe probe)
        { task.ContinueWith(delegate(Task result) { if (result.IsFaulted) { var ignored = result.Exception; probe.Kill(); } }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); }
        private static async Task DrainAfterKillAsync(Task all)
        {
            if (await Task.WhenAny(all, Task.Delay(5000)).ConfigureAwait(false) == all) { try { await all.ConfigureAwait(false); } catch { } }
            else ObserveFault(all);
        }
        private static void ObserveFault(Task task)
        { task.ContinueWith(delegate(Task result) { if (result.IsFaulted) { var ignored = result.Exception; } }, TaskScheduler.Default); }

        private sealed class PacketTimeline
        {
            // Raw ADTS has no authoritative duration field. ffprobe's stream
            // duration may be a bitrate estimate, unlike its decoded packet
            // timeline. Keep all packet/frame/source-duration checks below.
            internal bool CompareStreamDuration = true;
            private long packets, frames; private double first = Double.NaN, lastStart, lastEnd, sumDuration, streamDuration = Double.NaN;
            internal void Accept(string line)
            {
                if (String.IsNullOrWhiteSpace(line)) return;
                string[] fields = line.Split('|');
                if (fields[0] == "stream")
                {
                    foreach (string field in fields) if (field.StartsWith("duration=", StringComparison.Ordinal) && field != "duration=N/A") streamDuration = Number(field.Substring(9));
                    return;
                }
                if (fields[0] == "frame")
                {
                    bool audio = false; foreach (string field in fields) if (field == "media_type=audio") audio = true;
                    if (!audio || ++frames > 10000000) throw new InvalidDataException(VerificationFailure); return;
                }
                if (fields[0] != "packet") throw new InvalidDataException(VerificationFailure);
                double pts = Double.NaN, duration = Double.NaN;
                foreach (string field in fields)
                {
                    if (field.StartsWith("pts_time=", StringComparison.Ordinal)) pts = Number(field.Substring(9));
                    if (field.StartsWith("duration_time=", StringComparison.Ordinal)) duration = Number(field.Substring(14));
                }
                if (Double.IsNaN(pts) || Double.IsNaN(duration) || duration <= 0 || duration > 60 || Math.Abs(pts) > 1000000000 || ++packets > 10000000) throw new InvalidDataException(VerificationFailure);
                double end = pts + duration;
                if (packets == 1) { first = pts; lastEnd = end; }
                else if (pts < lastStart - 0.001 || pts > lastEnd + 0.25) throw new InvalidDataException("The downloaded audio contains an incomplete or discontinuous packet timeline.");
                lastStart = pts; lastEnd = Math.Max(lastEnd, end); sumDuration += duration;
            }
            private static double Number(string value)
            {
                double parsed; if (!Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) || Double.IsNaN(parsed) || Double.IsInfinity(parsed)) throw new InvalidDataException(VerificationFailure); return parsed;
            }
            internal AudioIntegrityResult Result()
            {
                double duration = lastEnd - first;
                if (packets == 0 || frames == 0 || Double.IsNaN(duration) || duration <= 0 || Math.Abs(sumDuration - duration) > Math.Max(0.25, packets * 0.000002)) throw new InvalidDataException(VerificationFailure);
                if (CompareStreamDuration && streamDuration > 0 && (duration < Math.Max(0, streamDuration - 1.0) || duration > streamDuration + 2.0)) throw new InvalidDataException("The audio packet duration does not match the file's stream duration.");
                return new AudioIntegrityResult { MeasuredDurationSeconds = duration, PacketCount = packets, DecodedFrameCount = frames, SourceDurationCompared = false };
            }
        }

        private sealed class OwnedProbe : IDisposable
        {
            private readonly object gate = new object();
            private SafeFileHandle job;
            private bool disposed;
            internal Process Process { get; private set; }
            internal OwnedProbe(string executable, IEnumerable<string> arguments)
            {
                try
                {
                    job = CreateJobObject(IntPtr.Zero, null);
                    if (job == null || job.IsInvalid) throw new IOException("The local verification process could not be isolated.");
                    JobLimits limits = new JobLimits(); limits.BasicLimitInformation.LimitFlags = 0x2000;
                    int size = Marshal.SizeOf(typeof(JobLimits)); IntPtr memory = Marshal.AllocHGlobal(size);
                    try { Marshal.StructureToPtr(limits, memory, false); if (!SetInformationJobObject(job, 9, memory, (uint)size)) throw new IOException("The local verification process could not be isolated."); }
                    finally { Marshal.FreeHGlobal(memory); }
                    List<string> quoted = new List<string>(); foreach (string argument in arguments) quoted.Add(Quote(argument));
                    ProcessStartInfo start = new ProcessStartInfo { FileName = executable, Arguments = String.Join(" ", quoted), WorkingDirectory = Path.GetDirectoryName(executable), UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
                    start.EnvironmentVariables.Remove("FFREPORT"); start.EnvironmentVariables["AV_LOG_FORCE_NOCOLOR"] = "1";
                    Process = new Process { StartInfo = start }; if (!Process.Start()) throw new IOException("The local verification process could not be started.");
                    var handle = Process.Handle;
                    if (!AssignProcessToJobObject(job, handle) && !Process.HasExited) throw new IOException("The local verification process could not be isolated.");
                    Process.StandardInput.Close();
                }
                catch { Dispose(); throw new IOException("The local verification process could not be started safely."); }
            }
            private static string Quote(string value)
            {
                StringBuilder result = new StringBuilder("\""); int slashes = 0;
                foreach (char character in value)
                {
                    if (character == '\\') { slashes++; continue; }
                    if (character == '"') { result.Append('\\', slashes * 2 + 1); result.Append('"'); slashes = 0; continue; }
                    result.Append('\\', slashes); slashes = 0; result.Append(character);
                }
                result.Append('\\', slashes * 2); result.Append('"'); return result.ToString();
            }
            internal void Kill()
            {
                lock (gate)
                {
                    if (disposed) return;
                    try { if (job != null && !job.IsInvalid && !job.IsClosed) TerminateJobObject(job, 1); } catch { }
                    try { if (Process != null && !Process.HasExited) Process.Kill(); } catch { }
                }
            }
            public void Dispose()
            {
                lock (gate)
                {
                    if (disposed) return; Kill(); disposed = true;
                    if (job != null) job.Dispose(); if (Process != null) Process.Dispose();
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)] private struct BasicLimits { internal long PerProcessUserTimeLimit, PerJobUserTimeLimit; internal uint LimitFlags; internal UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; internal uint ActiveProcessLimit; internal UIntPtr Affinity; internal uint PriorityClass, SchedulingClass; }
        [StructLayout(LayoutKind.Sequential)] private struct IoCounters { internal ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
        [StructLayout(LayoutKind.Sequential)] private struct JobLimits { internal BasicLimits BasicLimitInformation; internal IoCounters IoInfo; internal UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, IntPtr information, uint length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    }
}
