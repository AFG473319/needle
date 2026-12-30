using System;
using System.Collections.Generic;
using System.Linq;
using Needle.Models;

namespace Needle.Services
{
    public sealed class QueueService
    {
        private readonly List<Track> _items = new List<Track>();
        // Parallel to _items: true for songs the user queued explicitly (Play next / Add to
        // queue), false for songs Needle filled as playback context. Manual songs always play
        // before context songs and keep the order in which they were added.
        private readonly List<bool> _manual = new List<bool>();
        private readonly List<int> _shuffleOrder = new List<int>();
        private readonly Random _random = new Random();
        private int _currentIndex = -1;
        private int _shuffleCursor = -1;
        private bool _isShuffle;
        private RepeatMode _repeatMode = RepeatMode.Off;

        public IReadOnlyList<Track> Items => _items;
        public IReadOnlyList<bool> ManualFlags => _manual;
        public int CurrentIndex => _currentIndex;
        public Track? CurrentTrack => (_currentIndex >= 0 && _currentIndex < _items.Count) ? _items[_currentIndex] : null;
        public RepeatMode RepeatMode
        {
            get => _repeatMode;
            set => _repeatMode = value;
        }

        public bool IsShuffle
        {
            get => _isShuffle;
            set
            {
                if (_isShuffle == value) return;
                _isShuffle = value;
                RebuildShuffleOrder();
            }
        }

        public void SetQueue(IEnumerable<Track> tracks, int startIndex = 0, IReadOnlyList<bool>? manualFlags = null)
        {
            _items.Clear();
            _items.AddRange(tracks);
            _manual.Clear();
            for (var i = 0; i < _items.Count; i++)
                _manual.Add(manualFlags != null && i < manualFlags.Count && manualFlags[i]);
            _currentIndex = _items.Count == 0 ? -1 : Math.Clamp(startIndex, 0, _items.Count - 1);
            RebuildShuffleOrder();
        }

        public void Clear()
        {
            _items.Clear();
            _manual.Clear();
            _shuffleOrder.Clear();
            _currentIndex = -1;
            _shuffleCursor = -1;
        }

        /// <summary>Queues a song the user picked: after any earlier manual picks, before the
        /// songs Needle filled automatically as playback context.</summary>
        public void AddToEnd(Track track) => AddManualRange(new[] { track });

        /// <summary>Inserts a song right after the current one, or after previously queued
        /// manual picks so adding several songs one by one keeps their order.</summary>
        public void PlayNext(Track track) => AddManualRange(new[] { track });

        /// <summary>Adds a batch of user-picked songs in order, ahead of automatically queued ones.</summary>
        public void AddManualRange(IReadOnlyList<Track> tracks)
        {
            if (tracks.Count == 0)
                return;

            var insertAt = ManualInsertIndex();
            var count = tracks.Count;
            var wasEmpty = _items.Count == 0;

            _items.InsertRange(insertAt, tracks);
            _manual.InsertRange(insertAt, Enumerable.Repeat(true, count));
            if (_currentIndex < 0)
                _currentIndex = 0;

            var oldShuffleCount = _shuffleOrder.Count;
            if (oldShuffleCount == _items.Count - count)
            {
                for (var i = 0; i < oldShuffleCount; i++)
                {
                    if (_shuffleOrder[i] >= insertAt)
                        _shuffleOrder[i] += count;
                }

                // Find the slot right after the preceding manual pick (or the current song),
                // and keep the batch in the same order in shuffle mode.
                var anchor = insertAt - 1;
                var anchorPos = anchor >= 0 ? _shuffleOrder.IndexOf(anchor) : -1;
                var insertPos = anchorPos >= 0
                    ? anchorPos + 1
                    : (_isShuffle && _shuffleCursor >= 0
                        ? Math.Min(_shuffleCursor + 1, _shuffleOrder.Count)
                        : _shuffleOrder.Count);
                for (var i = 0; i < count; i++)
                    _shuffleOrder.Insert(insertPos + i, insertAt + i);
                if (wasEmpty)
                    _shuffleCursor = 0;
            }
            else
            {
                RebuildShuffleOrder(keepCursorAtCurrent: true);
            }
        }

        /// <summary>First upcoming auto-queued position, i.e. right after the last manual pick.</summary>
        private int ManualInsertIndex()
        {
            if (_items.Count == 0 || _currentIndex < 0)
                return _items.Count;

            var insertAt = Math.Min(_currentIndex + 1, _items.Count);
            for (var i = _currentIndex + 1; i < _items.Count; i++)
            {
                if (i < _manual.Count && _manual[i])
                    insertAt = i + 1;
            }
            return insertAt;
        }

        public bool RemoveAt(int index)
        {
            if (index < 0 || index >= _items.Count) return false;
            bool removedCurrent = index == _currentIndex;
            _items.RemoveAt(index);
            if (index < _manual.Count)
                _manual.RemoveAt(index);

            if (_items.Count == 0)
            {
                _currentIndex = -1;
                _shuffleOrder.Clear();
                _shuffleCursor = -1;
                return removedCurrent;
            }

            if (index < _currentIndex)
                _currentIndex--;
            else if (_currentIndex >= _items.Count)
                _currentIndex = _items.Count - 1;

            if (_shuffleOrder.Count == _items.Count + 1)
            {
                var removedPos = _shuffleOrder.IndexOf(index);
                _shuffleOrder.Remove(index);
                for (var i = 0; i < _shuffleOrder.Count; i++)
                {
                    if (_shuffleOrder[i] > index)
                        _shuffleOrder[i]--;
                }

                if (removedCurrent)
                {
                    if (_isShuffle && removedPos >= 0)
                    {
                        // Keep the upcoming shuffle suffix intact: the track that followed the
                        // removed one in shuffle order becomes current at the same cursor slot.
                        _shuffleCursor = Math.Min(removedPos, _shuffleOrder.Count - 1);
                        _currentIndex = _shuffleOrder[_shuffleCursor];
                    }
                    else
                    {
                        var pos = _currentIndex >= 0 ? _shuffleOrder.IndexOf(_currentIndex) : -1;
                        _shuffleCursor = pos >= 0 ? pos : Math.Min(_shuffleCursor, _shuffleOrder.Count - 1);
                    }
                }
                else if (removedPos >= 0 && removedPos < _shuffleCursor)
                {
                    _shuffleCursor--;
                }

                if (_shuffleCursor >= _shuffleOrder.Count)
                    _shuffleCursor = _shuffleOrder.Count - 1;
            }
            else
            {
                RebuildShuffleOrder(keepCursorAtCurrent: true);
            }

            return removedCurrent;
        }

        public void MoveItem(int oldIndex, int newIndex)
        {
            if (oldIndex < 0 || oldIndex >= _items.Count) return;
            if (newIndex < 0 || newIndex >= _items.Count || oldIndex == newIndex) return;

            var item = _items[oldIndex];
            _items.RemoveAt(oldIndex);
            _items.Insert(newIndex, item);
            if (oldIndex < _manual.Count)
            {
                var manual = _manual[oldIndex];
                _manual.RemoveAt(oldIndex);
                _manual.Insert(newIndex, manual);
            }

            if (_currentIndex == oldIndex)
                _currentIndex = newIndex;
            else if (oldIndex < _currentIndex && newIndex >= _currentIndex)
                _currentIndex--;
            else if (oldIndex > _currentIndex && newIndex <= _currentIndex)
                _currentIndex++;

            if (_shuffleOrder.Count == _items.Count)
            {
                for (var i = 0; i < _shuffleOrder.Count; i++)
                {
                    var v = _shuffleOrder[i];
                    if (v == oldIndex)
                        _shuffleOrder[i] = newIndex;
                    else if (oldIndex < newIndex && v > oldIndex && v <= newIndex)
                        _shuffleOrder[i] = v - 1;
                    else if (newIndex < oldIndex && v >= newIndex && v < oldIndex)
                        _shuffleOrder[i] = v + 1;
                }
            }
            else
            {
                RebuildShuffleOrder(keepCursorAtCurrent: true);
            }
        }

        public Track? SelectIndex(int index)
        {
            if (index < 0 || index >= _items.Count) return null;
            _currentIndex = index;
            if (_isShuffle)
            {
                var found = _shuffleOrder.IndexOf(index);
                if (found >= 0) _shuffleCursor = found;
                else RebuildShuffleOrder(keepCursorAtCurrent: true);
            }
            return _items[_currentIndex];
        }

        public Track? Next(bool isAutoAdvance, bool ignoreRepeatOne = false)
        {
            if (_items.Count == 0) return null;

            if (isAutoAdvance && !ignoreRepeatOne && _repeatMode == RepeatMode.One && _currentIndex >= 0)
                return _items[_currentIndex];

            if (_isShuffle)
            {
                EnsureShuffleValid();
                if (_shuffleCursor + 1 < _shuffleOrder.Count)
                {
                    _shuffleCursor++;
                    _currentIndex = _shuffleOrder[_shuffleCursor];
                    return _items[_currentIndex];
                }

                // Manual next behaves the same in linear and shuffle mode: with repeat off it
                // stops at the end of the queue instead of secretly wrapping and reshuffling.
                if (_repeatMode == RepeatMode.All || (!isAutoAdvance && _repeatMode != RepeatMode.Off))
                {
                    var last = _currentIndex;
                    RebuildShuffleOrder(keepCursorAtCurrent: false);
                    if (_shuffleOrder.Count > 1 && _shuffleOrder[0] == last)
                    {
                        var swapWith = _random.Next(1, _shuffleOrder.Count);
                        (_shuffleOrder[0], _shuffleOrder[swapWith]) = (_shuffleOrder[swapWith], _shuffleOrder[0]);
                    }
                    _shuffleCursor = 0;
                    _currentIndex = _shuffleOrder[0];
                    return _items[_currentIndex];
                }

                return null;
            }

            if (_currentIndex + 1 < _items.Count)
            {
                _currentIndex++;
                return _items[_currentIndex];
            }

            if (_repeatMode == RepeatMode.All || (!isAutoAdvance && _repeatMode != RepeatMode.Off))
            {
                _currentIndex = 0;
                return _items[_currentIndex];
            }

            return null;
        }

        public Track? Previous()
        {
            if (_items.Count == 0 || _currentIndex < 0) return null;

            if (_isShuffle)
            {
                EnsureShuffleValid();
                if (_shuffleCursor > 0)
                {
                    _shuffleCursor--;
                    _currentIndex = _shuffleOrder[_shuffleCursor];
                    return _items[_currentIndex];
                }
                if (_repeatMode == RepeatMode.All)
                {
                    _shuffleCursor = _shuffleOrder.Count - 1;
                    _currentIndex = _shuffleOrder[_shuffleCursor];
                    return _items[_currentIndex];
                }
                return _items[_currentIndex];
            }

            if (_currentIndex > 0)
            {
                _currentIndex--;
                return _items[_currentIndex];
            }

            if (_repeatMode == RepeatMode.All)
            {
                _currentIndex = _items.Count - 1;
                return _items[_currentIndex];
            }

            return _items[0];
        }

        public IReadOnlyList<string> GetTrackPaths() => _items.Select(t => t.FilePath).ToList();

        /// <summary>Swaps each item for the current library instance of the same file, so a track
        /// loaded before a rescan (favorites, tags, play count) stays in sync with it afterwards.
        /// Items with no entry in the map (the caller already removed anything truly gone) are left as-is.</summary>
        public void ReplaceSurvivingInstances(IReadOnlyDictionary<string, Track> byPath)
        {
            for (var i = 0; i < _items.Count; i++)
            {
                if (byPath.TryGetValue(_items[i].FilePath, out var fresh))
                    _items[i] = fresh;
            }
        }

        /// <summary>Re-points queued items whose file was adopted to a new path by a rename,
        /// before any stale-entry removal can treat them as deleted.</summary>
        public void RemapTrackPaths(IReadOnlyDictionary<string, string> oldToNew, IReadOnlyDictionary<string, Track> byPath)
        {
            for (var i = 0; i < _items.Count; i++)
            {
                if (oldToNew.TryGetValue(_items[i].FilePath, out var newPath)
                    && byPath.TryGetValue(newPath, out var fresh))
                    _items[i] = fresh;
            }
        }

        private void RebuildShuffleOrder(bool keepCursorAtCurrent = true)
        {
            _shuffleOrder.Clear();
            if (_items.Count == 0)
            {
                _shuffleCursor = -1;
                return;
            }

            for (int i = 0; i < _items.Count; i++)
                _shuffleOrder.Add(i);

            // Fisher-Yates shuffle
            for (int i = _shuffleOrder.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (_shuffleOrder[i], _shuffleOrder[j]) = (_shuffleOrder[j], _shuffleOrder[i]);
            }

            if (keepCursorAtCurrent && _currentIndex >= 0 && _currentIndex < _items.Count)
            {
                var pos = _shuffleOrder.IndexOf(_currentIndex);
                if (pos > 0)
                {
                    _shuffleOrder.RemoveAt(pos);
                    _shuffleOrder.Insert(0, _currentIndex);
                }
                _shuffleCursor = 0;
            }
            else
            {
                _shuffleCursor = -1;
            }
        }

        private void EnsureShuffleValid()
        {
            if (_shuffleOrder.Count != _items.Count)
                RebuildShuffleOrder(keepCursorAtCurrent: true);
        }
    }
}
