namespace OCP.Core.Documents.Editing;

/// <param name="Changed">The document changed, so results must be recalculated.</param>
/// <param name="PageNeedsSync">The host now holds a state the page does not know (an undo, or a request it refused); it must send the page the full state.</param>
/// <param name="Stale">The intent was based on a state the page has since been told to replace, and was ignored.</param>
public readonly record struct EditOutcome(bool Changed, bool PageNeedsSync, bool Stale);

/// <summary>
/// Applies the worksheet page's edit intents to a <see cref="WorksheetEditor"/> and keeps the
/// page and the host in step.
/// </summary>
/// <remarks>
/// The page applies its own edits locally before reporting them, so they need no reply other
/// than results. Changes the page did not make (undo, redo, or refusing an intent) leave the
/// page out of date: the host then sends the full state and records its revision as
/// <see cref="SyncedRevision"/>. Every intent carries the revision of the last full state the
/// page received; an intent older than <see cref="SyncedRevision"/> was made on a state that
/// has been replaced, and is ignored, because the page is about to be re-synchronised anyway.
/// </remarks>
public sealed class EditSession(WorksheetEditor editor)
{
    public WorksheetEditor Editor { get; } = editor;

    /// <summary>The revision of the last full state sent to the page.</summary>
    public long SyncedRevision { get; private set; } = editor.Revision;

    /// <summary>Records that the page has been sent the current full state.</summary>
    public void MarkSynced() => SyncedRevision = Editor.Revision;

    public EditOutcome Apply(EditIntent intent, long baseRevision)
    {
        // Undo and redo do not depend on what the page shows, so a quick second Ctrl+Z
        // counts even if it was pressed before the first one's new state arrived.
        if (baseRevision < SyncedRevision && intent is not (UndoIntent or RedoIntent))
            return new EditOutcome(false, false, Stale: true);

        switch (intent)
        {
            case InsertIntent insert:
            {
                var inserted = Editor.Insert(insert.Id, insert.Kind, insert.X, insert.Y, insert.Content, insert.Format, insert.Table, insert.Plot, insert.Solver, insert.Sketch);
                // The page already shows the region; if its id was taken, the page is wrong.
                return new EditOutcome(inserted, PageNeedsSync: !inserted, false);
            }

            case ContentIntent content:
                return Local(Editor.SetContent(content.Id, content.Content));

            case EndEditIntent:
                Editor.EndContentEditing();
                return new EditOutcome(false, false, false);

            case MoveIntent move:
                return Local(Editor.Move(move.Dx, move.Dy, move.Ids));

            case ResizeIntent resize:
                return HostChange(Editor.ResizeShown(resize.Id, resize.Width, resize.Height));

            case InputTableIntent table:
                return Local(Editor.SetInputTable(table.Table, table.X, table.Y, table.Columns));

            case WrapIntent wrap:
                return Local(Editor.SetFormulaWidth(wrap.Id, wrap.Width));

            case SectionIntent section:
                return HostChange(Editor.InsertSection(section.Id, section.Y, section.Height, section.Room));

            case CollapseIntent collapse:
                return Local(Editor.SetCollapsed(collapse.Id, collapse.Collapsed));

            case DeleteIntent delete:
                return Local(Editor.Delete(delete.Ids));

            case RemoveSpaceIntent space:
                return Local(Editor.RemoveSpace(space.Y, space.Height));

            case InsertSpaceIntent space:
                return Local(Editor.InsertSpace(space.Y, space.Height));

            case SolverIntent solver:
                return Local(Editor.SetSolver(solver.Id, solver.Solver));
            case PlotIntent plot:
                return Local(Editor.SetPlot(plot.Id, plot.Plot));

            case SketchIntent sketch:
                return Local(Editor.SetSketch(sketch.Id, sketch.Sketch));

            case ComponentIntent component:
                return Local(Editor.SetComponent(component.Id, component.Values, component.Name, component.Expanded));

            case TableIntent table:
                return Local(Editor.SetTable(table.Id, table.Table));

            case SelectIntent select:
                Editor.Select(select.Ids);
                return new EditOutcome(false, false, false);

            case UndoIntent:
                return HostChange(Editor.Undo());

            case RedoIntent:
                return HostChange(Editor.Redo());

            default:
                throw new InvalidOperationException($"Unhandled edit intent {intent.GetType().Name}.");
        }
    }

    // An edit the page made itself: it already shows the result.
    private static EditOutcome Local(bool changed) => new(changed, false, false);

    // A change only the host has made: the page must be sent it.
    private static EditOutcome HostChange(bool changed) => new(changed, PageNeedsSync: changed, false);
}
