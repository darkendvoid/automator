using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.Buying;
using Automator.Core.Selling;

namespace Automator.Core.Lists;

/// <summary>A named list kept in the configuration (a Buy list, a Sell list).</summary>
public interface INamedList
{
    Guid Id { get; }
    string Name { get; set; }
    int ItemCount();
}

/// <summary>One of the Buy tab's lists.</summary>
[Serializable]
public sealed class BuyListData : INamedList
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<BuyEntry> Items { get; set; } = new();

    public int ItemCount() => Items.Count(e => e.ItemId != 0);

    public BuyListData CopyAs(string name) => new()
    {
        Name = name,
        Items = Items.Select(e => new BuyEntry { ItemId = e.ItemId, ItemName = e.ItemName, Vendor = e.Vendor, Amount = e.Amount }).ToList(),
    };
}

/// <summary>One of the Sell tab's lists.</summary>
[Serializable]
public sealed class SellListData : INamedList
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<SellEntry> Items { get; set; } = new();

    public int ItemCount() => Items.Count(e => e.ItemId != 0);

    public SellListData CopyAs(string name) => new()
    {
        Name = name,
        Items = Items.Select(e => new SellEntry { ItemId = e.ItemId, ItemName = e.ItemName, Target = e.Target, Amount = e.Amount, Price = e.Price }).ToList(),
    };
}

/// <summary>
/// A set of named lists in the configuration and which one is in use: the one the tab shows and edits, and the
/// one a run uses. There is always at least one. Changes are saved straight away.
/// </summary>
public sealed class ListBook<T> where T : class, INamedList
{
    private readonly Func<List<T>> lists;
    private readonly Func<Guid> getActive;
    private readonly Action<Guid> setActive;
    private readonly Func<string, T> make;
    private readonly Func<T, string, T> copy;
    private readonly Action save;

    public ListBook(string kind, Func<List<T>> lists, Func<Guid> getActive, Action<Guid> setActive,
        Func<string, T> make, Func<T, string, T> copy, Action save)
    {
        Kind = kind;
        this.lists = lists;
        this.getActive = getActive;
        this.setActive = setActive;
        this.make = make;
        this.copy = copy;
        this.save = save;
    }

    /// <summary>"Buy list", "Sell list": also the first list's name.</summary>
    public string Kind { get; }

    public IReadOnlyList<T> All
    {
        get
        {
            Ensure();
            return lists();
        }
    }

    /// <summary>The list in use.</summary>
    public T Active
    {
        get
        {
            Ensure();
            var all = lists();
            var active = all.FirstOrDefault(l => l.Id == getActive());
            if (active != null) return active;
            setActive(all[0].Id);
            return all[0];
        }
    }

    /// <summary>
    /// The list a sequence step names (its id, as text), or the one in use when it names none. Null when the
    /// named list was deleted.
    /// </summary>
    public T? For(string? id)
    {
        if (id == null) return Active;
        return Guid.TryParse(id, out var g) ? All.FirstOrDefault(l => l.Id == g) : null;
    }

    public void Select(Guid id)
    {
        if (id == getActive() || lists().All(l => l.Id != id)) return;
        setActive(id);
        save();
    }

    /// <summary>A new, empty list, made the one in use.</summary>
    public void New(string name) => Add(make(UniqueName(name)));

    /// <summary>A copy of the list in use, made the one in use.</summary>
    public void Duplicate(string name) => Add(copy(Active, UniqueName(name)));

    public void Rename(string name)
    {
        var clean = Clean(name);
        if (clean.Length == 0 || clean == Active.Name) return;
        Active.Name = NameTaken(clean) ? UniqueName(clean) : clean;
        save();
    }

    /// <summary>Deletes the list in use; the one before it is used next. The last list can't be deleted.</summary>
    public bool Delete()
    {
        var all = lists();
        if (all.Count <= 1) return false;
        var index = all.IndexOf(Active);
        all.RemoveAt(index);
        setActive(all[Math.Max(0, index - 1)].Id);
        save();
        return true;
    }

    /// <summary>The name, or with " 2", " 3"... added when another list has it.</summary>
    public string UniqueName(string name)
    {
        var clean = Clean(name);
        if (clean.Length == 0) clean = Kind;
        var taken = lists().Select(l => l.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!taken.Contains(clean)) return clean;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{clean} {n}")) return $"{clean} {n}";
    }

    public bool NameTaken(string name)
    {
        var clean = Clean(name);
        return lists().Any(l => l.Id != getActive() && string.Equals(l.Name, clean, StringComparison.CurrentCultureIgnoreCase));
    }

    private void Add(T list)
    {
        lists().Add(list);
        setActive(list.Id);
        save();
    }

    private void Ensure()
    {
        var all = lists();
        if (all.Count > 0) return;
        var first = make(Kind);
        all.Add(first);
        setActive(first.Id);
    }

    private static string Clean(string name)
    {
        var clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > 60 ? clean[..60].Trim() : clean;
    }
}
