#if BASIS_FRAMEWORK_EXISTS
using System;
using System.Collections.Generic;
using System.Text;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// Snapshots, lists and names for the tracker feed, used again and again: some 190 packets a second with twenty trackers
    /// each would otherwise leave more than a megabyte of garbage every second. Rent on one thread, give back on any.
    /// </summary>
    public sealed class BasisSolarXRSnapshotPool
    {
        private const int LongestName = 128, MostNames = 128;
        private readonly Stack<SlimeVRTrackerSnapshot> _snapshots = new Stack<SlimeVRTrackerSnapshot>();
        private readonly Stack<List<SlimeVRTrackerSnapshot>> _lists = new Stack<List<SlimeVRTrackerSnapshot>>();
        private readonly List<string> _names = new List<string>();
        private readonly char[] _characters = new char[LongestName];

        public List<SlimeVRTrackerSnapshot> RentList()
        {
            lock (_lists)
            {
                return _lists.Count > 0 ? _lists.Pop() : new List<SlimeVRTrackerSnapshot>();
            }
        }

        public SlimeVRTrackerSnapshot Rent()
        {
            SlimeVRTrackerSnapshot snapshot;
            lock (_lists)
            {
                if (_snapshots.Count == 0)
                {
                    return new SlimeVRTrackerSnapshot();
                }
                snapshot = _snapshots.Pop();
            }
            snapshot.Clear();
            return snapshot;
        }

        /// <summary>Gives a list and its snapshots back. Nobody may look at them afterwards.</summary>
        public void Return(List<SlimeVRTrackerSnapshot> list)
        {
            lock (_lists)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    _snapshots.Push(list[i]);
                }
                list.Clear();
                _lists.Push(list);
            }
        }

        /// <summary>The text of a message, as the same string every time it comes. Only for the thread that rents.</summary>
        public string Text(ArraySegment<byte>? bytes)
        {
            if (!bytes.HasValue)
            {
                return null;
            }
            ArraySegment<byte> text = bytes.Value;
            if (text.Count == 0)
            {
                return string.Empty;
            }
            if (text.Count > LongestName)
            {
                return Encoding.UTF8.GetString(text.Array, text.Offset, text.Count);
            }
            int length = Encoding.UTF8.GetChars(text.Array, text.Offset, text.Count, _characters, 0);
            var characters = new ReadOnlySpan<char>(_characters, 0, length);
            for (int i = 0; i < _names.Count; i++)
            {
                if (characters.SequenceEqual(_names[i].AsSpan()))
                {
                    return _names[i];
                }
            }
            if (_names.Count >= MostNames)
            {
                _names.Clear();
            }
            var name = new string(_characters, 0, length);
            _names.Add(name);
            return name;
        }
    }
}
#endif
