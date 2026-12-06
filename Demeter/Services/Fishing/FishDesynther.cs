using System;
using System.Collections.Generic;
using System.Linq;

namespace Demeter.Services.Fishing;

/// <summary>What desynthesizing from the bags needs of the game.</summary>
public interface IDesynthWorld
{
    DateTime UtcNow { get; }
    int ItemCount(uint itemId);
    IReadOnlyList<BagStack> Stacks(uint itemId);

    /// <summary>Ask for a stack's item menu. False when it could not be asked for yet.</summary>
    bool OpenMenu(BagStack stack);

    /// <summary>Click "Desynthesis" on the open item menu (by its text). Missing: not unlocked, or not desynthesizable.</summary>
    SaddleClick ClickDesynth();

    /// <summary>The "SalvageDialog" asking to confirm one desynthesis is on screen.</summary>
    bool DialogOpen { get; }
    void Confirm();

    /// <summary>The "SalvageResult" window is on screen, and what it says came out.</summary>
    bool ResultOpen { get; }
    IReadOnlyList<(uint ItemId, int Quantity)> Results { get; }
    void CloseResult();
    void Log(string message);
}

public enum FishDesyntherState { Idle, Working, Done, Faulted }

/// <summary>
/// Desynthesizes the sell list's fish kept back for it (a spectral current's), one at a time, the way
/// the game does it by hand (recorded 2026-12-06): the item menu's Desynthesis, the confirm dialog, the
/// result window closed. A fish comes off the list only when the bag count drops. What came out is
/// logged and counted — the haloed sacks are what it is for.
/// </summary>
public sealed class FishDesynther
{
    private enum Step { Pick, Open, Click, Confirm, Result, Close }

    private static readonly TimeSpan StepWait = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(500);

    /// <summary>Far above any real catch: the never-loop cap.</summary>
    private const int MaxDesynths = 500;

    private readonly IDesynthWorld _world;
    private readonly Func<uint, string> _nameOf;
    private readonly Func<uint, bool> _forDesynth;
    private Dictionary<uint, int> _list = new();
    private Action _save = () => { };
    private readonly Dictionary<uint, int> _gotten = new();
    private readonly HashSet<uint> _refused = [];
    private Step _step;
    private DateTime _stepStart;
    private DateTime _lastPress;
    private uint _item;
    private int _heldBefore;
    private BagStack _stack;
    private int _done;

    public FishDesynther(IDesynthWorld world, Func<uint, string> nameOf, Func<uint, bool> forDesynth)
    {
        _world = world;
        _nameOf = nameOf;
        _forDesynth = forDesynth;
    }

    public FishDesyntherState State { get; private set; } = FishDesyntherState.Idle;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => State == FishDesyntherState.Working;

    /// <summary>What desynthesis gave this time, by item.</summary>
    public IReadOnlyDictionary<uint, int> Gotten => _gotten;

    /// <summary>How many fish on this list are waiting for desynthesis (and in the bag).</summary>
    public int Waiting(IReadOnlyDictionary<uint, int>? list)
        => list?.Where(l => _forDesynth(l.Key)).Sum(l => Math.Min(l.Value, _world.ItemCount(l.Key))) ?? 0;

    public void Begin(Dictionary<uint, int> list, Action save)
    {
        _list = list;
        _save = save;
        _gotten.Clear();
        _refused.Clear();
        _done = 0;
        if (Waiting(list) == 0)
        {
            Finish("nothing on the sell list to desynthesize");
            return;
        }
        _world.Log($"Desynthesizing {Waiting(list)} spectral-current fish.");
        State = FishDesyntherState.Working;
        Next(Step.Pick, _world.UtcNow);
    }

    public void Cancel()
    {
        if (!Busy)
            return;
        if (_world.ResultOpen)
            _world.CloseResult();
        State = FishDesyntherState.Faulted;
        Status = "stopped";
        _world.Log("Desynthesis: stopped.");
    }

    public FishDesyntherState Tick()
    {
        if (State != FishDesyntherState.Working)
            return State;
        var now = _world.UtcNow;
        if (now - _lastPress < Gap)
            return State;
        if (_step != Step.Pick && now - _stepStart > StepWait)
        {
            GiveUp($"no answer at the {_step.ToString().ToLowerInvariant()} step");
            return State;
        }

        switch (_step)
        {
            case Step.Pick:
                Pick(now);
                break;
            case Step.Open:
                _lastPress = now;
                if (_world.OpenMenu(_stack))
                    Next(Step.Click, now);
                break;
            case Step.Click:
                _lastPress = now;
                switch (_world.ClickDesynth())
                {
                    case SaddleClick.Clicked:
                        Next(Step.Confirm, now);
                        break;
                    case SaddleClick.Missing:
                        // No Desynthesis on the menu: not unlocked, or this one cannot be. Nothing else will go either way.
                        Fail($"{_nameOf(_item)}'s menu has no Desynthesis — is desynthesis unlocked (a crafter at 30, \"Gone to Pieces\")?");
                        break;
                }
                break;
            case Step.Confirm:
                if (_world.DialogOpen)
                {
                    _lastPress = now;
                    _world.Confirm();
                    Next(Step.Result, now);
                }
                break;
            case Step.Result:
                if (_world.ResultOpen && _world.Results.Count > 0)
                    Next(Step.Close, now);
                break;
            case Step.Close:
                if (_world.ItemCount(_item) >= _heldBefore)
                    break;   // the bag has not caught up yet
                foreach (var (item, quantity) in _world.Results)
                    _gotten[item] = _gotten.GetValueOrDefault(item) + quantity;
                _world.Log($"Desynthesized {_nameOf(_item)}: " + string.Join(", ", _world.Results.Select(r => $"{_nameOf(r.ItemId)} ×{r.Quantity}")) + ".");
                var left = _list.GetValueOrDefault(_item) - (_heldBefore - _world.ItemCount(_item));
                if (left > 0)
                    _list[_item] = left;
                else
                    _list.Remove(_item);
                _save();
                _done++;
                _lastPress = now;
                _world.CloseResult();
                Next(Step.Pick, now);
                break;
        }
        return State;
    }

    private void Pick(DateTime now)
    {
        if (_world.ResultOpen)
        {
            _lastPress = now;
            _world.CloseResult();
            return;
        }
        foreach (var item in _list.Keys.Where(i => _forDesynth(i) && !_refused.Contains(i)).OrderBy(i => i).ToList())
        {
            var held = _world.ItemCount(item);
            if (held <= 0 || _list[item] <= 0)
            {
                _list.Remove(item);
                _save();
                continue;
            }
            if (_done >= MaxDesynths || _world.Stacks(item).FirstOrDefault() is not { Quantity: > 0 } stack)
                continue;
            _item = item;
            _stack = stack;
            _heldBefore = held;
            Status = $"Desynthesizing {_nameOf(item)}";
            Next(Step.Open, now);
            return;
        }
        Finish(_done == 0
            ? "nothing desynthesized"
            : $"desynthesized {_done} fish: " + string.Join(", ", _gotten.OrderByDescending(g => g.Value).Select(g => $"{_nameOf(g.Key)} ×{g.Value}")));
    }

    private void Next(Step step, DateTime now)
    {
        _step = step;
        _stepStart = now;
    }

    private void GiveUp(string why)
    {
        _refused.Add(_item);
        _world.Log($"{_nameOf(_item)} not desynthesized — {why}.");
        Next(Step.Pick, _world.UtcNow);
    }

    private void Finish(string why)
    {
        State = FishDesyntherState.Done;
        Status = char.ToUpperInvariant(why[0]) + why[1..] + ".";
        _world.Log($"Desynthesis: {why}.");
    }

    private void Fail(string why)
    {
        State = FishDesyntherState.Faulted;
        Status = why;
        _world.Log($"Desynthesis stopped: {why}");
    }
}
