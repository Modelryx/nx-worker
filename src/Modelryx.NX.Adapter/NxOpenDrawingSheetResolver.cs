#if MODELRYX_NXOPEN
using NXOpen;
using NXOpen.Annotations;
using NXOpen.UF;
using Modelryx.NX.Automation;
using DrawingSheet = NXOpen.Drawings.DrawingSheet;

namespace Modelryx.NX.Adapter;

internal sealed partial class NxOpenSimplePartBackend
{
    private sealed class DrawingSheetResolver
    {
        private readonly Dictionary<Tag, int> _pages;
        private readonly Dictionary<Tag, int> _viewPages = new();
        private readonly Dictionary<string, HashSet<int>> _namedViews = new(StringComparer.Ordinal);
        private readonly Dictionary<Tag, int?> _associations = new();
        private readonly List<string> _warnings;

        public DrawingSheetResolver(DrawingSheet[] sheets, List<string> warnings)
        {
            _warnings = warnings;
            _pages = sheets.Select((sheet, index) => (sheet.Tag, Page: index + 1))
                .ToDictionary(pair => pair.Tag, pair => pair.Page);

            for (var index = 0; index < sheets.Length; index++)
            {
                AddView(sheets[index].View, index + 1);
                foreach (var view in sheets[index].GetDraftingViews()) AddView(view, index + 1);
            }
        }

        public int? PageFor(Annotation annotation)
        {
            if (_associations.TryGetValue(annotation.Tag, out var cached)) return cached;
            var candidates = new HashSet<int>();
            void AddTag(Tag tag)
            {
                if (_viewPages.TryGetValue(tag, out var mappedPage)) candidates.Add(mappedPage);
                try
                {
                    UFSession.GetUFSession().Draw.AskDrawingOfView(tag, out var drawing);
                    if (_pages.TryGetValue(drawing, out var page)) candidates.Add(page);
                }
                catch (NXException) { /* Model-only views do not establish a drawing sheet. */ }
            }
            var dependency = NxEvidenceCapture.Optional("annotation view dependency", () =>
            {
                UFSession.GetUFSession().View.AskViewDependentStatus(annotation.Tag, out var dependent, out var name);
                return (Dependent: dependent, Name: name);
            }, (Dependent: 0, Name: ""), _warnings);
            if (dependency.Dependent == 1 && _namedViews.TryGetValue(dependency.Name, out var named) && named.Count == 1)
                candidates.UnionWith(named);
            if (candidates.Count == 0)
            {
                // GetViews is a model-PMI API; NX rejects it on ordinary drafting annotations.
                try { foreach (var view in annotation.GetViews()) AddTag(view.Tag); }
                catch (NXException) { /* Use native drafting dependency/member evidence instead. */ }
                if (annotation is Note)
                {
                    var tag = NxEvidenceCapture.Optional("drawing member view for note", () =>
                    {
                        UFSession.GetUFSession().Draw.AskViewOfNote(annotation.Tag, out var view);
                        return view;
                    }, Tag.Null, _warnings);
                    if (tag != Tag.Null) AddTag(tag);
                }
            }
            // Conflicting native associations must never be resolved by collection order.
            int? resolved = candidates.Count == 1 ? candidates.Single() : null;
            _associations[annotation.Tag] = resolved;
            return resolved;
        }

        public int? PageForCell(DisplayableObject cell) => NxEvidenceCapture.Optional<int?>("title-block cell sheet", () =>
        {
            if (cell is Annotation annotation && PageFor(annotation) is { } direct) return direct;
            var uf = UFSession.GetUFSession();
            uf.Tabnot.AskRowOfCell(cell.Tag, out var row);
            uf.Tabnot.AskSectionOfRow(row, out var section);
            return NXOpen.Utilities.NXObjectManager.Get(section) is Annotation table ? PageFor(table) : null;
        }, null, _warnings);

        private void AddView(View view, int page)
        {
            _viewPages[view.Tag] = page;
            if (string.IsNullOrWhiteSpace(view.Name)) return;
            if (!_namedViews.TryGetValue(view.Name, out var matches)) _namedViews[view.Name] = matches = [];
            matches.Add(page);
            // UF_VIEW reports drafting view names with the documented @0 suffix.
            if (!_namedViews.TryGetValue(view.Name + "@0", out var qualified)) _namedViews[view.Name + "@0"] = qualified = [];
            qualified.Add(page);
        }
    }
}
#endif
