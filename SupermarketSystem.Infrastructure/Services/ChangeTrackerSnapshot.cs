using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using SupermarketSystem.Infrastructure.Persistence;

namespace SupermarketSystem.Infrastructure.Services;

/// <summary>العملية ما بتنعاد بأمان بعد عطل عابر - ما انحفظ إشي، والمستخدم بيعيد المحاولة.</summary>
public sealed class OperationNotRetriableException : Exception
{
    public OperationNotRetriableException() : base("تعذّرت إعادة العملية بأمان بعد عطل عابر بقاعدة البيانات.")
    {
    }
}

/// <summary>
/// حالة متتبِّع EF قبل المعاملة، لإعادة المحاولة. اللي انضاف بالمحاولة الفاشلة بينشال، واللي كان موجود بيرجع بقيمه. لو ما رجع بالضبط
/// (كيان بمجموعة سطور تغيّرت بالذاكرة) بنوقف بخطأ واضح بدل ما نحفظ نص عملية.
/// </summary>
internal sealed class ChangeTrackerSnapshot
{
    private sealed record Entry(object Entity, EntityState State, PropertyValues Current, PropertyValues? Original);

    private readonly List<Entry> _entries;

    private ChangeTrackerSnapshot(List<Entry> entries) => _entries = entries;

    public static ChangeTrackerSnapshot Take(AppDbContext context) => new(context.ChangeTracker.Entries()
        .Where(e => e.State != EntityState.Detached)
        .Select(e => new Entry(e.Entity, e.State, e.CurrentValues.Clone(), e.State == EntityState.Added ? null : e.OriginalValues.Clone()))
        .ToList());

    public void Restore(AppDbContext context)
    {
        var tracker = context.ChangeTracker;
        var detectChanges = tracker.AutoDetectChangesEnabled;
        tracker.AutoDetectChangesEnabled = false;
        try
        {
            tracker.Clear();
            foreach (var saved in _entries)
            {
                var entry = context.Entry(saved.Entity);
                entry.State = saved.State == EntityState.Added ? EntityState.Added : EntityState.Unchanged;
                if (saved.Original is not null)
                {
                    entry.OriginalValues.SetValues(saved.Original);
                }

                entry.CurrentValues.SetValues(saved.Current);
                entry.State = saved.State;
            }
        }
        finally
        {
            tracker.AutoDetectChangesEnabled = detectChanges;
        }

        var after = tracker.Entries().Where(e => e.State is not (EntityState.Detached or EntityState.Unchanged)).ToDictionary(e => e.Entity, ReferenceEqualityComparer.Instance);
        var expected = _entries.Where(e => e.State != EntityState.Unchanged).ToList();
        if (after.Count != expected.Count || expected.Any(e => !after.TryGetValue(e.Entity, out var now) || now.State != e.State))
        {
            throw new OperationNotRetriableException();
        }
    }
}
