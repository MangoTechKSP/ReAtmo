using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ReAtmo.Importers
{
    /// <summary>What happened to one body during an import, in plain words.</summary>
    public sealed class BodyReport
    {
        public string SourceBody;
        public string TargetBody;
        public double Scale = 1.0;
        public string ScaleOrigin;
        public bool HasAtmosphere;

        public readonly List<string> Layers = new List<string>();
        private readonly List<string> notes = new List<string>();
        private readonly List<string> dropped = new List<string>();
        private readonly HashSet<string> seen = new HashSet<string>();

        public IList<string> Notes { get { return notes; } }
        public IList<string> DroppedItems { get { return dropped; } }

        /// <summary>Something that was converted but is an approximation or rests on an assumption.</summary>
        public void Note(string text) { if (seen.Add("n:" + text)) notes.Add(text); }

        /// <summary>Something in the source that has no counterpart and was left out.</summary>
        public void Dropped(string text) { if (seen.Add("d:" + text)) dropped.Add(text); }

        // Remarks that apply to several layers or keys are collected and printed as one line each.
        private readonly List<KeyValuePair<string, List<string>>> noteGroups = new List<KeyValuePair<string, List<string>>>();
        private readonly List<KeyValuePair<string, List<string>>> droppedGroups = new List<KeyValuePair<string, List<string>>>();

        public void NoteFor(string what, string item) { AddToGroup(noteGroups, what, item); }
        public void DroppedFor(string what, string item) { AddToGroup(droppedGroups, what, item); }

        private static void AddToGroup(List<KeyValuePair<string, List<string>>> groups, string what, string item)
        {
            foreach (KeyValuePair<string, List<string>> g in groups)
            {
                if (g.Key != what) continue;
                if (!g.Value.Contains(item)) g.Value.Add(item);
                return;
            }
            groups.Add(new KeyValuePair<string, List<string>>(what, new List<string> { item }));
        }

        /// <summary>Folds the grouped remarks into the plain lists. Called once, after the body is fully converted.</summary>
        public void Seal()
        {
            foreach (KeyValuePair<string, List<string>> g in noteGroups) Note(g.Key + ": " + string.Join(", ", g.Value.ToArray()));
            foreach (KeyValuePair<string, List<string>> g in droppedGroups) Dropped(g.Key + ": " + string.Join(", ", g.Value.ToArray()));
            noteGroups.Clear();
            droppedGroups.Clear();
        }
    }

    public sealed class ImportReport
    {
        public string SourceName;
        public string Profile;
        public int SkippedPatchNodes;
        public readonly List<BodyReport> Bodies = new List<BodyReport>();
        public readonly List<string> General = new List<string>();

        public int LayerCount
        {
            get
            {
                int n = 0;
                foreach (BodyReport b in Bodies) n += b.Layers.Count;
                return n;
            }
        }

        public string ToText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("ReAtmo import report");
            sb.AppendLine("source:  " + SourceName);
            sb.AppendLine("profile: " + Profile);
            sb.AppendLine("result:  " + Bodies.Count + " bodies, " + LayerCount + " cloud layers");
            foreach (string g in General) sb.AppendLine("note:    " + g);
            if (SkippedPatchNodes > 0)
                sb.AppendLine("note:    " + SkippedPatchNodes + " ModuleManager patch nodes were ignored. Patches only take effect when the "
                    + "source is installed in GameData and read through the game database.");
            sb.AppendLine();

            foreach (BodyReport b in Bodies)
            {
                bool moved = b.SourceBody != b.TargetBody;
                sb.AppendLine("== " + b.TargetBody + (moved ? "  (from " + b.SourceBody + ")" : ""));
                if (moved || b.Scale != 1.0)
                    sb.AppendLine("   lengths scaled by " + b.Scale.ToString("0.####", CultureInfo.InvariantCulture)
                        + (string.IsNullOrEmpty(b.ScaleOrigin) ? "" : "  (" + b.ScaleOrigin + ")"));
                sb.AppendLine("   atmosphere: " + (b.HasAtmosphere ? "converted" : "none in source"));
                foreach (string l in b.Layers) sb.AppendLine("   layer: " + l);
                if (b.Notes.Count > 0)
                {
                    sb.AppendLine("   approximated or assumed:");
                    foreach (string n in b.Notes) sb.AppendLine("     - " + n);
                }
                if (b.DroppedItems.Count > 0)
                {
                    sb.AppendLine("   not carried over:");
                    foreach (string d in b.DroppedItems) sb.AppendLine("     - " + d);
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }
    }
}
