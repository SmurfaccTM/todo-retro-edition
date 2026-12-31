namespace RetroTodo.Core;

/// <summary>Where a dragged task would land: in front of row <paramref name="Gap"/>.</summary>
public readonly record struct DropPlace(int Gap, string? ParentId, string? PreviousId);

public static class TaskOrder
{
    /// <summary>Puts each subtask below its parent. A subtask whose parent is not included stands on its own.</summary>
    public static List<TaskItem> Arrange(IEnumerable<TaskItem> tasks)
    {
        var sorted = tasks.OrderBy(t => t.SortOrder).ToList();
        var ids = sorted.Select(t => t.Id).ToHashSet();
        bool IsSub(TaskItem t) => t.ParentId is not null && ids.Contains(t.ParentId);
        var children = sorted.Where(IsSub).ToLookup(t => t.ParentId);
        return sorted.Where(t => !IsSub(t)).SelectMany(t => children[t.Id].Prepend(t)).ToList();
    }

    /// <summary>Works out what dropping a task between two rows means.</summary>
    /// <param name="rows">The rows as shown, without the dragged task and its subtasks.</param>
    /// <param name="wantSub">The person is holding it to the right, where subtasks are.</param>
    /// <param name="canBeSub">False for a task that has subtasks itself.</param>
    public static DropPlace Drop(IReadOnlyList<(string Id, string? Parent)> rows, int gap, bool wantSub, bool canBeSub)
    {
        if (!canBeSub)
            while (gap < rows.Count && rows[gap].Parent is not null)
                gap++;
        if (gap == 0) return new DropPlace(0, null, null);

        var above = rows[gap - 1];
        var amongSubs = gap < rows.Count && rows[gap].Parent is not null;
        return canBeSub && (wantSub || amongSubs)
            ? new DropPlace(gap, above.Parent ?? above.Id, above.Parent is null ? null : above.Id)
            : new DropPlace(gap, null, above.Parent ?? above.Id);
    }
}
