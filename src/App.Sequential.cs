// YRT-GPT. The active playback run follows the current queue and playback mode.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private enum PlaybackMode { Order, Shuffle, RepeatOne, RepeatList }

        private PlaybackMode playbackMode = PlaybackMode.Order;
        private readonly List<MusicItem> sequentialQueue = new List<MusicItem>();
        private readonly List<MusicItem> shuffleOrder = new List<MusicItem>();
        private readonly List<MusicItem> queuePlayNext = new List<MusicItem>();
        private readonly HashSet<MusicItem> failedPlaybackRows = new HashSet<MusicItem>();
        private readonly Random playbackRandom = new Random();
        private int shufflePosition;
        private int sequentialIndex = -1;
        private long sequentialSession;
        private long sequentialTrackGeneration = -1;
        private long sequentialTerminalGeneration = -1;
        private long sequentialAdvanceWorkerEpoch = -1;
        private string sequentialTrackUrl;
        private bool sequentialAutoActive, sequentialOpening, sequentialAdvancePending, sequentialLastFailed;

        private static string PlaybackModeLabel(PlaybackMode mode)
        {
            switch (mode)
            {
                case PlaybackMode.Shuffle: return "Shuffle";
                case PlaybackMode.RepeatOne: return "Repeat one";
                case PlaybackMode.RepeatList: return "Repeat playlist";
                default: return "Play in order";
            }
        }

        private void SetPlaybackMode(PlaybackMode mode)
        {
            if (closing || IsDisposed || Disposing) return;
            if (mode != playbackMode)
            {
                playbackMode = mode;
                ResetShuffle();
                player.SetRepeatOne(mode == PlaybackMode.RepeatOne);
                ScheduleSettingsSave();
            }
            RefreshV1352Player(player.Current);
        }

        private void RestorePlaybackMode(string value)
        {
            PlaybackMode saved;
            if (Enum.TryParse(value, out saved) && Enum.IsDefined(typeof(PlaybackMode), saved))
                playbackMode = saved;
            player.SetRepeatOne(playbackMode == PlaybackMode.RepeatOne);
        }

        private void ResetShuffle()
        {
            shuffleOrder.Clear();
            shufflePosition = 0;
            if (sequentialIndex < 0) return;
            shuffleOrder.Add(sequentialQueue[sequentialIndex]);
            if (playbackMode != PlaybackMode.Shuffle) return;
            List<MusicItem> remaining = sequentialQueue.FindAll(item => !Object.ReferenceEquals(item, sequentialQueue[sequentialIndex]));
            ShuffleRows(remaining);
            shuffleOrder.AddRange(remaining);
        }

        private void ShuffleRows(List<MusicItem> rows)
        {
            for (int i = rows.Count - 1; i > 0; i--)
            {
                int j = playbackRandom.Next(i + 1);
                MusicItem item = rows[i];
                rows[i] = rows[j];
                rows[j] = item;
            }
        }

        private void AppendShuffleRound()
        {
            List<MusicItem> round = new List<MusicItem>(sequentialQueue);
            ShuffleRows(round);
            if (Object.ReferenceEquals(round[0], shuffleOrder[shufflePosition]))
            {
                int swap = playbackRandom.Next(1, round.Count);
                round[0] = round[swap];
                round[swap] = shuffleOrder[shufflePosition];
            }
            int trim = Math.Max(0, shuffleOrder.Count - Math.Max(32, sequentialQueue.Count));
            if (trim != 0)
            {
                shuffleOrder.RemoveRange(0, trim);
                shufflePosition -= trim;
            }
            shuffleOrder.AddRange(round);
        }

        private bool CanNavigatePlayback(int direction)
        {
            if (closing || sequentialIndex < 0 || sequentialQueue.Count < 2) return false;
            if (playbackMode == PlaybackMode.RepeatList) return true;
            if (playbackMode == PlaybackMode.Shuffle)
                return direction > 0 || shufflePosition > 0;
            return direction > 0 ? sequentialIndex + 1 < sequentialQueue.Count : sequentialIndex > 0;
        }

        private int MovePlaybackIndex(int direction, bool automatic, bool failed)
        {
            if (sequentialIndex < 0 || sequentialQueue.Count == 0) return -1;
            if (automatic && playbackMode == PlaybackMode.RepeatOne)
                return failed ? -1 : sequentialIndex;
            if (playbackMode == PlaybackMode.Shuffle && sequentialQueue.Count > 1)
            {
                if (shuffleOrder.Count == 0) ResetShuffle();
                if (direction < 0) return shufflePosition > 0 ? sequentialQueue.IndexOf(shuffleOrder[--shufflePosition]) : -1;
                if (queuePlayNext.Count > 0)
                {
                    MusicItem priority = queuePlayNext[0];
                    int upcomingIndex = shuffleOrder.FindIndex(shufflePosition + 1, row => Object.ReferenceEquals(row, priority));
                    if (upcomingIndex >= 0) shuffleOrder.RemoveAt(upcomingIndex);
                    shuffleOrder.Insert(++shufflePosition, priority);
                    return sequentialQueue.IndexOf(priority);
                }
                do
                {
                    if (shufflePosition + 1 >= shuffleOrder.Count) AppendShuffleRound();
                    shufflePosition++;
                }
                while (automatic && failedPlaybackRows.Contains(shuffleOrder[shufflePosition]));
                return sequentialQueue.IndexOf(shuffleOrder[shufflePosition]);
            }
            int next = sequentialIndex + direction;
            if (next >= 0 && next < sequentialQueue.Count) return next;
            if (playbackMode == PlaybackMode.RepeatList)
                return next < 0 ? sequentialQueue.Count - 1 : 0;
            return -1;
        }

        private static bool IsContinuingPlayback(PlaybackSnapshot snapshot)
        {
            return snapshot != null && !String.IsNullOrEmpty(snapshot.Url) &&
                (snapshot.State == "Playing" || snapshot.State == "Buffering" || snapshot.State == "Paused" || snapshot.State == "Loading");
        }

        private static bool SameSequentialRow(MusicItem first, MusicItem second)
        {
            if (first == null || second == null || !String.Equals(ItemKey(first), ItemKey(second), StringComparison.Ordinal)) return false;
            return String.IsNullOrEmpty(first.FilePath) || String.IsNullOrEmpty(second.FilePath) ||
                String.Equals(first.FilePath, second.FilePath, StringComparison.OrdinalIgnoreCase);
        }

        private void InvalidateSequentialPlayback(bool clearList)
        {
            sequentialSession++;
            sequentialAutoActive = false;
            sequentialOpening = false;
            sequentialAdvancePending = false;
            sequentialLastFailed = false;
            sequentialTrackGeneration = sequentialTerminalGeneration = -1;
            sequentialTrackUrl = null;
            failedPlaybackRows.Clear();
            if (!clearList) return;
            sequentialQueue.Clear();
            queuePlayNext.Clear();
            sequentialIndex = -1;
            ResetShuffle();
        }

        private static MusicItem CloneSequentialItem(MusicItem value)
        {
            return new MusicItem { Title = value.Title, Artist = value.Artist, ProviderId = value.ProviderId,
                SourceId = value.SourceId, SourcePage = value.SourcePage, FilePath = value.FilePath, ArtworkUrl = value.ArtworkUrl,
                DurationSeconds = value.DurationSeconds, State = value.State, Detail = value.Detail,
                ReceivedBytes = value.ReceivedBytes, TotalBytes = value.TotalBytes,
                BytesPerSecond = value.BytesPerSecond, ProgressPercent = value.ProgressPercent, ProgressText = value.ProgressText };
        }

        private void StartSequentialPlaybackSession(MusicItem selected)
        {
            InvalidateSequentialPlayback(true);
            int sameSource = -1;
            foreach (MusicItem source in DisplayedItems)
            {
                if (source == null) continue;
                if (Object.ReferenceEquals(source, selected)) sequentialIndex = sequentialQueue.Count;
                if (sameSource < 0 && SameSequentialRow(source, selected)) sameSource = sequentialQueue.Count;
                sequentialQueue.Add(CloneSequentialItem(source));
            }
            if (sequentialIndex < 0) sequentialIndex = sameSource;
            if (sequentialIndex < 0)
            {
                sequentialQueue.Clear();
                sequentialQueue.Add(CloneSequentialItem(selected));
                sequentialIndex = 0;
            }
            sequentialAutoActive = true;
            ResetShuffle();
            PlaybackQueueChanged(sequentialIndex);
        }

        private async Task PlayExplicitSequentialItemAsync(MusicItem item)
        {
            if (SameSequentialRow(item, currentTrack) && playback != null &&
                (playback.State == "Playing" || playback.State == "Buffering" || playback.State == "Paused"))
            {
                CancelSeekDrag();
                await PlayWithAudioCacheAsync(item);
                return;
            }
            if (desktop.AppendOnly && libraryPage != "Search")
            {
                InvalidateSequentialPlayback(false);
                int index = sequentialQueue.FindIndex(track => SameSequentialRow(track, item));
                if (index < 0)
                {
                    index = sequentialQueue.Count;
                    sequentialQueue.Add(CloneSequentialItem(item));
                }
                sequentialAutoActive = true;
                SetQueuePlaybackIndex(index);
                ResetShuffle();
            }
            else StartSequentialPlaybackSession(item);
            await OpenExplicitQueueTrackAsync();
        }

        private async Task NavigatePlaybackAsync(int direction)
        {
            if (!CanNavigatePlayback(direction)) return;
            int next = MovePlaybackIndex(direction, false, false);
            if (next < 0) return;
            InvalidateSequentialPlayback(false);
            sequentialAutoActive = true;
            SetQueuePlaybackIndex(next);
            await OpenExplicitQueueTrackAsync();
        }

        private async Task OpenExplicitQueueTrackAsync()
        {
            CancelPlaybackOpening();
            if (experimentalLyricsEnabled) CancelExperimentalLyrics();
            player.Stop();
            ReleaseCachedPlayback();
            CancelSeekDrag();
            await OpenSequentialItemAsync(sequentialSession, sequentialQueue[sequentialIndex]);
        }

        private bool SequentialSessionIsActive(long epoch)
        {
            return epoch == sequentialSession && sequentialAutoActive && !closing && !IsDisposed && !Disposing;
        }

        private async Task OpenSequentialItemAsync(long epoch, MusicItem item)
        {
            long before = player.Current.Generation;
            string failure = null;
            sequentialOpening = true;
            sequentialTrackGeneration = sequentialTerminalGeneration = -1;
            sequentialTrackUrl = null;
            try
            {
                // A second queue occurrence of the same song is a new playback.
                // The stop notification from the previous occurrence can still be pending.
                currentTrack = null;
                Task<string> opening = PlayWithAudioCacheAsync(item);
                UpdatePlaybackPrefetch(sequentialQueue, sequentialIndex);
                failure = await opening;
            }
            finally
            {
                if (epoch == sequentialSession) sequentialOpening = false;
                if (SequentialSessionIsActive(epoch))
                {
                    PlaybackSnapshot current = player.Current;
                    bool newSource = IsCurrentTrack(item) && current.Generation > before && !String.IsNullOrEmpty(current.Url);
                    if (failure != null) QueueSequentialAdvance(epoch, true, failure);
                    else if (newSource && (IsContinuingPlayback(current) || current.State == "Ended" || current.State == "Failed"))
                    {
                        sequentialTrackGeneration = current.Generation;
                        sequentialTrackUrl = current.Url;
                        ObserveSequentialPlayback(current);
                    }
                    else QueueSequentialAdvance(epoch, true, current.Error);
                }
                if (!closing && !IsDisposed) RefreshV1352Player(player.Current);
            }
        }

        private void ObserveSequentialPlayback(PlaybackSnapshot snapshot)
        {
            if (!SequentialSessionIsActive(sequentialSession) || sequentialOpening || openingPreview || snapshot == null ||
                snapshot.Generation != sequentialTrackGeneration || !String.Equals(snapshot.Url, sequentialTrackUrl, StringComparison.Ordinal) ||
                snapshot.Generation == sequentialTerminalGeneration) return;
            if (snapshot.State == "Playing") failedPlaybackRows.Clear();
            if (snapshot.State != "Ended" && snapshot.State != "Failed") return;
            if (snapshot.State == "Ended" && playbackMode == PlaybackMode.RepeatOne && snapshot.RepeatOne) return;
            sequentialTerminalGeneration = snapshot.Generation;
            QueueSequentialAdvance(sequentialSession, snapshot.State == "Failed", snapshot.Error);
        }

        private bool NotifySequentialSourceFailure(PlaybackSnapshot interrupted, string reason)
        {
            if (!SequentialSessionIsActive(sequentialSession) || sequentialOpening || openingPreview || interrupted == null ||
                interrupted.Generation != sequentialTrackGeneration || !String.Equals(interrupted.Url, sequentialTrackUrl, StringComparison.Ordinal) ||
                interrupted.Generation == sequentialTerminalGeneration) return false;
            sequentialTerminalGeneration = interrupted.Generation;
            QueueSequentialAdvance(sequentialSession, true, reason);
            return true;
        }

        private void QueueSequentialAdvance(long epoch, bool failed, string reason)
        {
            if (!SequentialSessionIsActive(epoch) || sequentialAdvancePending) return;
            if (failed)
            {
                MusicItem failedTrack = sequentialQueue[sequentialIndex];
                failedPlaybackRows.Add(failedTrack);
                if (String.IsNullOrWhiteSpace(reason))
                {
                    AppendHistory(I18n.T("Skipped {0}: unable to play this song.", failedTrack.Title));
                    SetPlaybackStatus("Skipped {0}: unable to play this song.", true, failedTrack.Title);
                }
                else
                {
                    AppendHistory(I18n.T("Skipped {0}: {1}", failedTrack.Title, reason));
                    SetPlaybackStatus("Skipped {0}: {1}", true, failedTrack.Title, reason);
                }
            }
            else failedPlaybackRows.Clear();
            sequentialLastFailed = failed;
            sequentialAdvancePending = true;
            AdvanceSequentialPlaybackAsync(epoch);
        }

        private async void AdvanceSequentialPlaybackAsync(long epoch)
        {
            if (sequentialAdvanceWorkerEpoch == epoch) return;
            sequentialAdvanceWorkerEpoch = epoch;
            try
            {
                while (SequentialSessionIsActive(epoch) && sequentialAdvancePending)
                {
                    while (SequentialSessionIsActive(epoch) && (openingPreview || sequentialOpening))
                        await Task.Delay(40);
                    await Task.Delay(1);
                    if (!SequentialSessionIsActive(epoch) || !sequentialAdvancePending) return;
                    sequentialAdvancePending = false;
                    int next = failedPlaybackRows.Count >= sequentialQueue.Count ? -1 : MovePlaybackIndex(1, true, sequentialLastFailed);
                    if (next < 0)
                    {
                        sequentialAutoActive = false;
                        sequentialTrackGeneration = -1;
                        AppendHistory(I18n.T("List playback finished."));
                        RefreshPlaybackQueueRows(-1);
                        RefreshV1352Player(player.Current);
                        return;
                    }
                    SetQueuePlaybackIndex(next);
                    await OpenSequentialItemAsync(epoch, sequentialQueue[sequentialIndex]);
                }
            }
            catch (Exception error)
            {
                if (SequentialSessionIsActive(epoch))
                {
                    sequentialAutoActive = false;
                    sequentialAdvancePending = false;
                    RefreshPlaybackQueueRows(-1);
                    RefreshV1352Player(player.Current);
                    AppendHistory(I18n.T("Playback failed: {0}", error.Message));
                }
            }
            finally { if (sequentialAdvanceWorkerEpoch == epoch) sequentialAdvanceWorkerEpoch = -1; }
        }
    }
}
