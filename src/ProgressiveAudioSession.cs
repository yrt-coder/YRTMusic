// YRT-GPT. One bounded network producer with independent playback and cache readers.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    /// <summary>
    /// Takes ownership of response only after successful construction. Callers own the
    /// session lifetime and may give OpenRead to the range server and encrypted writer.
    /// Completion means verified source EOF, not player completion or cache commit.
    /// </summary>
    public sealed class ProgressiveAudioSession : IDisposable
    {
        public const long MaximumLength = 128L * 1024 * 1024;
        public const int SegmentSize = 65536;
        private readonly object gate = new object();
        private readonly AudioResponse response;
        private readonly long? expectedLength;
        private readonly long limit;
        private readonly FileStream spool;
        private readonly int readTimeoutMilliseconds;
        private readonly List<byte[]> segments = new List<byte[]>();
        private readonly HashSet<Reader> readers = new HashSet<Reader>();
        private readonly CancellationTokenSource cancellation;
        private readonly CancellationToken producerToken;
        private CancellationTokenRegistration cancellationRegistration;
        private TaskCompletionSource<bool> changed = Signal();
        private long available;
        private bool complete, disposed;
        private Exception failure;
        private int responseDisposed;

        public ProgressiveAudioSession(AudioResponse response, long expectedLength,
            CancellationToken token, int readTimeoutMilliseconds = 20000)
            : this(response, expectedLength, token, readTimeoutMilliseconds, false)
        { }

        internal static ProgressiveAudioSession ForPlayback(AudioResponse response, CancellationToken token)
        {
            if (response == null) throw new ArgumentNullException("response");
            return new ProgressiveAudioSession(response, response.Length, token, 20000, true);
        }

        private ProgressiveAudioSession(AudioResponse response, long? expectedLength,
            CancellationToken token, int readTimeoutMilliseconds, bool allowSpool)
        {
            if (response == null) throw new ArgumentNullException("response");
            if (response.Stream == null || !response.Stream.CanRead) throw new ArgumentException("A readable audio response is required.", "response");
            if ((!expectedLength.HasValue && !allowSpool) || expectedLength <= 0 ||
                expectedLength > (allowSpool ? AudioSources.MaximumTrackBytes : MaximumLength))
                throw new ArgumentOutOfRangeException("expectedLength", "The audio length is outside the supported range.");
            if (response.Length.HasValue && response.Length.Value != expectedLength) throw new ArgumentException("The expected audio length differs from its response.", "expectedLength");
            ValidateTimeout(readTimeoutMilliseconds);
            token.ThrowIfCancellationRequested();
            this.response = response;
            this.expectedLength = expectedLength;
            limit = expectedLength ?? AudioSources.MaximumTrackBytes;
            this.readTimeoutMilliseconds = readTimeoutMilliseconds;
            if (!expectedLength.HasValue || expectedLength.Value > MaximumLength)
            {
                // Ordinary cache audio is already unencrypted. A separate, uniquely
                // created handle keeps progressive bytes unpublished and is removed
                // by Windows when the last handle closes, including on process exit.
                string path = Path.Combine(Path.GetTempPath(), "YRT-audio-" + Guid.NewGuid().ToString("N") + ".part");
                spool = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    SegmentSize, FileOptions.DeleteOnClose);
            }
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            producerToken = cancellation.Token;
            cancellationRegistration = producerToken.Register(OnCancellation);
            Completion = Task.Run((Func<Task>)ProduceAsync);
            Completion.ContinueWith(delegate(Task result)
            {
                // Observe the fault even when a disposed owner no longer awaits; await
                // Completion still reports the same fault to the owning operation.
                if (result.IsFaulted) { var ignored = result.Exception; }
                cancellationRegistration.Dispose(); cancellation.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        public long Length { get { return expectedLength.GetValueOrDefault(); } }
        internal long? ExpectedLength { get { return expectedLength; } }
        internal string MimeType { get { return response.MimeType; } }
        public long BufferedBytes { get { lock (gate) return available; } }
        public bool IsComplete { get { lock (gate) return complete && !disposed; } }
        public Task Completion { get; private set; }

        public Stream OpenRead()
        {
            lock (gate)
            {
                ThrowIfDisposed();
                Reader value = new Reader(this, readTimeoutMilliseconds); readers.Add(value); return value;
            }
        }

        private static TaskCompletionSource<bool> Signal()
        { return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
        private void NotifyLocked()
        {
            TaskCompletionSource<bool> previous = changed; changed = Signal();
            Monitor.PulseAll(gate); previous.TrySetResult(true);
        }
        private static void ValidateTimeout(int value)
        { if (value <= 0 || value > 20000) throw new ArgumentOutOfRangeException("readTimeoutMilliseconds", "The timeout must be between 1 and 20000 milliseconds."); }
        private void ThrowIfDisposed()
        { if (disposed) throw new ObjectDisposedException("ProgressiveAudioSession"); }
        private void ValidateReaderLocked(Reader reader)
        { ThrowIfDisposed(); if (reader.Closed) throw new ObjectDisposedException("ProgressiveAudioReader"); }
        private static void ValidateBuffer(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException("offset");
        }
        private void ThrowFailureLocked()
        { if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw(); }

        private async Task ProduceAsync()
        {
            byte[] eofProbe = new byte[1];
            byte[] spoolBuffer = spool == null ? null : new byte[SegmentSize];
            try
            {
                bool eof = false;
                while (true)
                {
                    byte[] target; int offset, count;
                    lock (gate)
                    {
                        ThrowIfDisposed(); producerToken.ThrowIfCancellationRequested();
                        if (available == limit) break;
                        if (spoolBuffer != null)
                        {
                            target = spoolBuffer;
                            offset = 0;
                        }
                        else
                        {
                            int index = checked((int)(available / SegmentSize));
                            offset = (int)(available % SegmentSize);
                            if (index == segments.Count)
                                segments.Add(new byte[(int)Math.Min(SegmentSize, limit - (long)index * SegmentSize)]);
                            target = segments[index];
                        }
                        count = (int)Math.Min(target.Length - offset, limit - available);
                    }
                    int received = await ReadSourceAsync(target, offset, count).ConfigureAwait(false);
                    if (received == 0)
                    {
                        if (expectedLength.HasValue) throw new EndOfStreamException("The audio source ended before its declared length.");
                        eof = true;
                        break;
                    }
                    if (received < 0 || received > count) throw new InvalidDataException("The audio source returned an invalid byte count.");
                    lock (gate)
                    {
                        if (disposed) { Array.Clear(target, 0, target.Length); throw new ObjectDisposedException("ProgressiveAudioSession"); }
                        producerToken.ThrowIfCancellationRequested();
                        if (spool != null)
                        {
                            spool.Position = available;
                            spool.Write(target, offset, received);
                        }
                        available += received;
                        NotifyLocked();
                    }
                }
                if (!eof && await ReadSourceAsync(eofProbe, 0, 1).ConfigureAwait(false) != 0)
                    throw new InvalidDataException("The audio source exceeded its supported length.");
                lock (gate)
                {
                    ThrowIfDisposed(); producerToken.ThrowIfCancellationRequested();
                    if (available == 0) throw new InvalidDataException("The audio source was empty.");
                    complete = true; NotifyLocked();
                }
            }
            catch (Exception error)
            {
                Exception outcome = producerToken.IsCancellationRequested ? new OperationCanceledException(producerToken) : error;
                lock (gate) { if (failure == null) failure = outcome; NotifyLocked(); }
                ExceptionDispatchInfo.Capture(outcome).Throw();
                throw;
            }
            finally
            {
                Array.Clear(eofProbe, 0, eofProbe.Length);
                if (spoolBuffer != null) Array.Clear(spoolBuffer, 0, spoolBuffer.Length);
                DisposeResponse();
            }
        }

        private async Task<int> ReadSourceAsync(byte[] buffer, int offset, int count)
        {
            producerToken.ThrowIfCancellationRequested();
            Task<int> read = response.Stream.ReadAsync(buffer, offset, count, producerToken);
            using (CancellationTokenSource delayCancellation = CancellationTokenSource.CreateLinkedTokenSource(producerToken))
            {
                Task delay = Task.Delay(readTimeoutMilliseconds, delayCancellation.Token);
                Task winner = await Task.WhenAny(read, delay).ConfigureAwait(false);
                if (winner == read)
                {
                    delayCancellation.Cancel();
                    return await read.ConfigureAwait(false);
                }
                Exception outcome = producerToken.IsCancellationRequested ? (Exception)new OperationCanceledException(producerToken) : new TimeoutException("The audio source did not provide data within the timeout.");
                lock (gate) { if (failure == null) failure = outcome; NotifyLocked(); }
                // A transport must honor disposal. If it completes a pending read
                // late, clear its destination again and observe any pending fault.
                ObserveLateRead(read, buffer);
                DisposeResponse(); ExceptionDispatchInfo.Capture(outcome).Throw();
                throw new InvalidOperationException();
            }
        }

        private void ObserveLateRead(Task<int> read, byte[] buffer)
        {
            read.ContinueWith(delegate(Task<int> pending)
            {
                lock (gate) Array.Clear(buffer, 0, buffer.Length);
                if (pending.IsFaulted) { var ignored = pending.Exception; }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private void OnCancellation()
        {
            lock (gate)
            {
                if (!complete && failure == null) failure = new OperationCanceledException(producerToken);
                NotifyLocked();
            }
            DisposeResponse();
        }
        private void DisposeResponse()
        {
            if (Interlocked.Exchange(ref responseDisposed, 1) != 0) return;
            try { response.Dispose(); } catch { }
        }

        private bool TryReadLocked(Reader reader, byte[] buffer, int offset, int count, out int result)
        {
            ValidateReaderLocked(reader); ThrowFailureLocked(); result = 0;
            if (count == 0) return true;
            long remaining = available - reader.Cursor;
            if (remaining > 0)
            {
                int wanted = (int)Math.Min(count, remaining), copied = 0;
                if (spool != null)
                {
                    spool.Position = reader.Cursor;
                    result = spool.Read(buffer, offset, wanted);
                    if (result <= 0) throw new EndOfStreamException("The progressive audio buffer was truncated.");
                    reader.Cursor += result;
                    return true;
                }
                while (copied < wanted)
                {
                    int index = (int)(reader.Cursor / SegmentSize), within = (int)(reader.Cursor % SegmentSize);
                    int take = Math.Min(wanted - copied, segments[index].Length - within);
                    Buffer.BlockCopy(segments[index], within, buffer, offset + copied, take);
                    copied += take; reader.Cursor += take;
                }
                result = copied; return true;
            }
            // Even a read at declared Length waits for the actual EOF validation.
            return complete && reader.Cursor == available;
        }
        private static int RemainingMilliseconds(Stopwatch elapsed, int timeout)
        { return Math.Max(0, timeout - (int)Math.Min(Int32.MaxValue, elapsed.ElapsedMilliseconds)); }
        private int Read(Reader reader, byte[] buffer, int offset, int count)
        {
            ValidateBuffer(buffer, offset, count); Stopwatch elapsed = Stopwatch.StartNew(); int timeout = reader.Timeout;
            lock (gate)
            {
                for (;;)
                {
                    int result; if (TryReadLocked(reader, buffer, offset, count, out result)) return result;
                    int remaining = RemainingMilliseconds(elapsed, timeout);
                    if (remaining == 0) throw new TimeoutException("The requested audio bytes have not buffered within the timeout.");
                    Monitor.Wait(gate, remaining);
                }
            }
        }
        private async Task<int> ReadAsync(Reader reader, byte[] buffer, int offset, int count, CancellationToken token)
        {
            ValidateBuffer(buffer, offset, count); Stopwatch elapsed = Stopwatch.StartNew(); int timeout = reader.Timeout;
            for (;;)
            {
                token.ThrowIfCancellationRequested(); Task signal;
                lock (gate)
                {
                    int result; if (TryReadLocked(reader, buffer, offset, count, out result)) return result;
                    signal = changed.Task;
                }
                int remaining = RemainingMilliseconds(elapsed, timeout);
                if (remaining == 0) throw new TimeoutException("The requested audio bytes have not buffered within the timeout.");
                using (CancellationTokenSource waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    Task delay = Task.Delay(remaining, waitCancellation.Token);
                    Task winner = await Task.WhenAny(signal, delay).ConfigureAwait(false);
                    if (winner == signal) { waitCancellation.Cancel(); continue; }
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("The requested audio bytes have not buffered within the timeout.");
                }
            }
        }
        private long Seek(Reader reader, long offset, SeekOrigin origin)
        {
            lock (gate)
            {
                ValidateReaderLocked(reader); long selected;
                long length = ReaderLengthLocked();
                try { selected = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? checked(reader.Cursor + offset) : origin == SeekOrigin.End ? checked(length + offset) : -1; }
                catch (OverflowException) { throw new IOException("The seek target is outside the audio stream."); }
                if (origin != SeekOrigin.Begin && origin != SeekOrigin.Current && origin != SeekOrigin.End) throw new ArgumentOutOfRangeException("origin");
                if (selected < 0 || selected > length) throw new IOException("The seek target is outside the audio stream.");
                reader.Cursor = selected; return selected;
            }
        }
        private long ReaderLengthLocked()
        {
            if (expectedLength.HasValue) return expectedLength.Value;
            if (complete) return available;
            throw new NotSupportedException("The audio length is not known.");
        }

        private void CloseReader(Reader reader)
        { lock (gate) { if (reader.Closed) return; reader.Closed = true; readers.Remove(reader); NotifyLocked(); } }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return; disposed = true;
                foreach (Reader reader in readers) reader.Closed = true;
                readers.Clear();
                foreach (byte[] segment in segments) Array.Clear(segment, 0, segment.Length);
                segments.Clear(); available = 0; NotifyLocked();
                if (spool != null) spool.Dispose();
            }
            try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
            DisposeResponse();
        }

        private sealed class Reader : Stream
        {
            private readonly ProgressiveAudioSession owner;
            internal long Cursor; internal bool Closed; internal int Timeout;
            internal Reader(ProgressiveAudioSession owner, int timeout) { this.owner = owner; Timeout = timeout; }
            private bool Usable { get { lock (owner.gate) return !Closed && !owner.disposed; } }
            public override bool CanRead { get { return Usable; } }
            public override bool CanSeek { get { lock (owner.gate) return (owner.expectedLength.HasValue || owner.complete) && !Closed && !owner.disposed; } }
            public override bool CanWrite { get { return false; } }
            public override bool CanTimeout { get { return true; } }
            public override int ReadTimeout { get { return Volatile.Read(ref Timeout); } set { ValidateTimeout(value); Volatile.Write(ref Timeout, value); } }
            public override long Length { get { lock (owner.gate) { owner.ValidateReaderLocked(this); return owner.ReaderLengthLocked(); } } }
            public override long Position { get { lock (owner.gate) { owner.ValidateReaderLocked(this); return Cursor; } } set { owner.Seek(this, value, SeekOrigin.Begin); } }
            public override int Read(byte[] buffer, int offset, int count) { return owner.Read(this, buffer, offset, count); }
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) { return owner.ReadAsync(this, buffer, offset, count, cancellationToken); }
            public override long Seek(long offset, SeekOrigin origin) { return owner.Seek(this, offset, origin); }
            public override void Flush() { lock (owner.gate) owner.ValidateReaderLocked(this); }
            public override void SetLength(long value) { throw new NotSupportedException("The audio stream is read-only."); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException("The audio stream is read-only."); }
            protected override void Dispose(bool disposing) { if (disposing) owner.CloseReader(this); base.Dispose(disposing); }
        }
    }
}
