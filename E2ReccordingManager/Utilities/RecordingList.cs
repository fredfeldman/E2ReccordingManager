using E2ReccordingManager.Models;

namespace E2ReccordingManager.Utilities
{
    /// <summary>
    /// Adds searching, sorting and remembered ticks to a ListView of recordings.
    /// Actions only ever apply to rows that are currently shown.
    /// </summary>
    public class RecordingList
    {
        private readonly ListView listView;
        private readonly string[] columnTitles;
        private readonly Dictionary<Recording, ListViewItem> rows = new();
        private List<Recording> all = new();
        private HashSet<Recording> ticked = new();
        private string filter = string.Empty;
        private int sortColumn = -1;
        private bool sortDescending;
        private bool updating;

        /// <summary>Raised when ticks or the shown rows change.</summary>
        public event Action? Changed;

        public RecordingList(ListView listView)
        {
            this.listView = listView;
            columnTitles = listView.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToArray();
            listView.ShowItemToolTips = true;
            listView.ItemChecked += (_, e) =>
            {
                if (updating) return;
                SetTicked((Recording)e.Item.Tag!, e.Item.Checked);
                Changed?.Invoke();
            };
            listView.ColumnClick += (_, e) =>
            {
                sortDescending = sortColumn == e.Column && !sortDescending;
                sortColumn = e.Column;
                Rebuild();
            };
        }

        public IReadOnlyList<Recording> All => all;
        public bool HasRows => listView.Items.Count > 0;
        public bool HasTargets => listView.SelectedItems.Count > 0 || TickedRows().Any();

        public string Summary
        {
            get
            {
                var chosen = TickedRows().ToList();
                var shown = filter.Length > 0 ? $"Showing {listView.Items.Count} of {all.Count}" : $"{all.Count} recordings";
                return chosen.Count == 0 ? shown : $"{shown}, {chosen.Count} ticked ({Recording.FormatSize(chosen.Sum(r => r.FileSizeBytes))})";
            }
        }

        public void SetRecordings(IEnumerable<Recording> recordings)
        {
            var tickedKeys = ticked.Select(Key).ToHashSet();
            all = recordings.ToList();
            ticked = all.Where(r => tickedKeys.Contains(Key(r))).ToHashSet();
            Rebuild();
        }

        public void Remove(ICollection<Recording> recordings)
        {
            if (recordings.Count == 0) return;
            SetRecordings(all.Except(recordings));
        }

        public void SetFilter(string text)
        {
            filter = text.Trim();
            Rebuild();
        }

        public void TickAll(bool value)
        {
            updating = true;
            listView.BeginUpdate();
            foreach (ListViewItem item in listView.Items)
            {
                item.Checked = value;
                SetTicked((Recording)item.Tag!, value);
            }
            listView.EndUpdate();
            updating = false;
            Changed?.Invoke();
        }

        /// <summary>
        /// The recordings an action applies to: ticked rows, or highlighted rows if none are ticked.
        /// From the context menu, a highlighted row that is not ticked takes priority,
        /// so the action always includes the row that was right-clicked.
        /// </summary>
        public List<Recording> GetTargets(bool fromContextMenu)
        {
            var chosen = TickedRows().ToList();
            var highlighted = listView.SelectedItems.Cast<ListViewItem>().Select(i => (Recording)i.Tag!).ToList();
            var useHighlighted = fromContextMenu
                ? highlighted.Count == 0 || highlighted.Any(r => !ticked.Contains(r))
                : chosen.Count == 0;
            return useHighlighted ? highlighted : chosen;
        }

        /// <summary>Shows program information that arrived after the row was added.</summary>
        public void Refresh(Recording recording)
        {
            if (rows.TryGetValue(recording, out var item))
            {
                Fill(item, recording);
            }
        }

        private static string Key(Recording recording) => recording.LocalFilePath ?? recording.FileName;

        private IEnumerable<Recording> TickedRows()
        {
            return listView.Items.Cast<ListViewItem>().Select(i => (Recording)i.Tag!).Where(ticked.Contains);
        }

        private void SetTicked(Recording recording, bool value)
        {
            if (value) ticked.Add(recording);
            else ticked.Remove(recording);
        }

        private void Rebuild()
        {
            var highlighted = listView.SelectedItems.Cast<ListViewItem>().Select(i => Key((Recording)i.Tag!)).ToHashSet();
            var words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var shown = Sort(all.Where(r => words.All(w => Matches(r, w))));

            updating = true;
            listView.BeginUpdate();
            try
            {
                for (int i = 0; i < columnTitles.Length; i++)
                {
                    listView.Columns[i].Text = i == sortColumn ? $"{columnTitles[i]} {(sortDescending ? "▼" : "▲")}" : columnTitles[i];
                }

                listView.Items.Clear();
                rows.Clear();
                foreach (var recording in shown)
                {
                    var item = new ListViewItem(Enumerable.Repeat("", columnTitles.Length).ToArray()) { Tag = recording };
                    Fill(item, recording);
                    rows.Add(recording, item);
                }
                listView.Items.AddRange(rows.Values.ToArray());
                foreach (var (recording, item) in rows)
                {
                    if (ticked.Contains(recording)) item.Checked = true;
                    if (highlighted.Contains(Key(recording))) item.Selected = true;
                }
            }
            finally
            {
                listView.EndUpdate();
                updating = false;
            }
            Changed?.Invoke();
        }

        private static void Fill(ListViewItem item, Recording recording)
        {
            var values = new[]
            {
                recording.Title, recording.ServiceName, recording.FormattedDate,
                recording.FormattedDuration, recording.FormattedSize, recording.FileName
            };
            for (int i = 0; i < values.Length; i++)
            {
                if (item.SubItems[i].Text != values[i]) item.SubItems[i].Text = values[i];
            }

            if (recording.HasEITData)
            {
                item.ToolTipText = recording.GetToolTip();
                item.ForeColor = Color.FromArgb(0, 100, 0);
            }
        }

        private static bool Matches(Recording r, string word)
        {
            return new[]
            {
                r.Title, r.ServiceName, r.FileName, r.Description, r.DescriptionExtended,
                r.EITTitle, r.EITShortDescription, r.EITExtendedDescription
            }.Any(s => s.Contains(word, StringComparison.CurrentCultureIgnoreCase));
        }

        private IEnumerable<Recording> Sort(IEnumerable<Recording> recordings)
        {
            Func<Recording, IComparable>? key = sortColumn switch
            {
                0 => r => r.Title,
                1 => r => r.ServiceName,
                2 => r => r.RecordingDate,
                3 => r => r.EffectiveDurationSeconds,
                4 => r => r.FileSizeBytes,
                5 => r => r.FileName,
                _ => null
            };

            if (key == null) return recordings;
            return sortDescending ? recordings.OrderByDescending(key) : recordings.OrderBy(key);
        }
    }
}
