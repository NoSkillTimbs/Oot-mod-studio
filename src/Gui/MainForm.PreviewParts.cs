using OotModStudio.Preview;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// Models and Characters tabs: the parts of the model in the 3D preview, with a tick box each (like the import
/// screen's Parts list). Unticking hides that part in the preview, to look under a hat or at one layer; the game
/// files are not changed. A part is one mesh name with its material splits (Body, Body_1, ...) folded together
/// (<see cref="PartGroups"/>). The list is open from the start (clicking the header folds it); the side panels scroll
/// when it doesn't fit.
public sealed partial class MainForm
{
    readonly List<(Func<ModelViewport?> Viewport, Action<ModelViewport, PreviewModel?> Fill)> _previewParts = [];

    /// A Parts list for the preview that <paramref name="viewport"/> returns; filled whenever
    /// <see cref="ShowInViewport"/> shows a model there.
    /// <param name="fillBox">Fill the parent (a tab page) instead of a foldable section; the header is left out and
    /// <paramref name="onCount"/> gets the "15/15" count for the tab's caption.</param>
    Control PreviewPartsPanel(Func<ModelViewport?> viewport, bool fillBox = false, Action<string>? onCount = null)
    {
        const int MaxRows = 8;
        var list = new CheckedListBox { CheckOnClick = true, IntegralHeight = false, BorderStyle = fillBox ? BorderStyle.None : BorderStyle.FixedSingle, HorizontalScrollbar = true };
        var note = new Label { AutoSize = false, Height = 20, Tag = "muted", UseMnemonic = false, AutoEllipsis = true, Text = "Untick to hide in the preview only." };
        var groups = new List<(string Part, List<string> Meshes)>();
        bool filling = false;
        ModelViewport? shownIn = null;

        var fold = new FoldingList(list) { Padding = fillBox ? new Padding(0) : new Padding(0, 2, 0, 2) };
        fold.Header.Height = 26; fold.Header.Padding = new Padding(0, 6, 0, 0);
        fold.CanFold = () => groups.Count > 0;
        fold.Caption = _ => groups.Count == 0 ? "Parts (pick a model)" : $"Parts ({list.CheckedItems.Count} of {groups.Count} shown)";
        fold.BodyHeight = open => fillBox ? 1 : open && groups.Count > 0 ? FoldingList.Rows(groups.Count, 1, MaxRows, list.ItemHeight) : 0;
        fold.AddBelow(note);
        if (fillBox)
        {
            fold.Dock = DockStyle.Fill;
            fold.HeaderShown = false;
            note.Padding = new Padding(4, 3, 0, 0);
            fold.Relaid += () =>
            {
                onCount?.Invoke(groups.Count == 0 ? "" : $"{list.CheckedItems.Count}/{groups.Count}");
                note.Text = groups.Count == 0 ? "Pick a character to list its parts." : "Untick to hide in the preview only.";
            };
        }

        void Apply()
        {
            if (shownIn == null) return;
            shownIn.HiddenParts.Clear();
            for (int i = 0; i < groups.Count; i++)
                if (!list.GetItemChecked(i)) foreach (var m in groups[i].Meshes) shownIn.HiddenParts.Add(m);
            shownIn.Invalidate();
        }
        void Fill(ModelViewport vp, PreviewModel? model)
        {
            shownIn = vp;
            vp.HiddenParts.Clear();
            filling = true;
            list.BeginUpdate();
            list.Items.Clear(); groups.Clear();
            if (model != null)
            {
                var drawn = model.Meshes.Where(m => m.Visible && m.Indices.Length > 0).ToList();
                groups.AddRange(PartGroups.Fold(drawn.Select(m => m.Name)));
                foreach (var g in groups)
                {
                    long tri = drawn.Where(m => g.Meshes.Contains(m.Name)).Sum(m => (long)m.Indices.Length / 3);
                    list.Items.Add($"{g.Part}  ({tri:N0} triangles)", true);
                }
            }
            list.EndUpdate();
            filling = false;
            fold.Relayout();
        }

        list.ItemCheck += (_, _) => { if (!filling) BeginInvoke(() => { Apply(); fold.Relayout(); }); };
        _previewParts.Add((viewport, Fill));
        fold.Relayout();
        return fold;
    }

    /// Refills the Parts list of the tab whose preview just changed model.
    void FillPreviewParts(ModelViewport vp, PreviewModel? model)
    {
        foreach (var (get, fill) in _previewParts)
            if (ReferenceEquals(get(), vp)) fill(vp, model);
    }
}
