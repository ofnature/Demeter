using System;
using System.Collections.Generic;
using System.Linq;

namespace Demeter.Services.Fishing;

/// <summary>One stack in the chocobo saddlebag: which of its containers, which slot, what, how many.</summary>
public readonly record struct SaddleStack(int Container, int Slot, uint ItemId, int Quantity);

public enum SaddleClick { NotReady, Clicked, Missing }

/// <summary>What taking things out of the chocobo saddlebag needs of the game.</summary>
public interface ISaddlebagWorld
{
    DateTime UtcNow { get; }

    /// <summary>
    /// How many of the item the game's item search remembers in the saddlebag (kept even with the
    /// window shut); null when it remembers nothing at all — never opened, so unknown.
    /// </summary>
    int? Remembered(uint itemId);

    bool IsOpen { get; }
    void Open();
    void Close();

    /// <summary>The saddlebag's stacks, read live — empty until the window has loaded them.</summary>
    IReadOnlyList<SaddleStack> Stacks { get; }

    /// <summary>Open the stack's item menu. False when it could not be asked for yet.</summary>
    bool OpenMenu(SaddleStack stack);

    /// <summary>Click "Remove All from Saddlebag" on the open item menu (by its text, any language).</summary>
    SaddleClick ClickRemoveAll();
    int BagCount(uint itemId);
    void Log(string message);
}

public enum SaddlebagFetchState { Idle, Opening, Taking, Closing, Done }

/// <summary>
/// Take every stack of some items out of the chocobo saddlebag into the bags: the window opened
/// (its containers load only then), each stack's "Remove All from Saddlebag", the window shut.
/// Nothing here ever stops the caller: no saddlebag, a full bag or a refused move is logged and it
/// is done. Charon's saddlebag entrusting, the other way round (the user's own code).
/// </summary>
public sealed class SaddlebagFetch
{
    private static readonly TimeSpan OpenWait = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan StepWait = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(400);

    /// <summary>Far above any real saddlebag: the never-loop cap.</summary>
    private const int MaxMoves = 70;

    private readonly ISaddlebagWorld _world;
    private readonly Func<uint, string> _nameOf;
    private HashSet<uint> _items = [];
    private readonly HashSet<uint> _refused = [];
    private DateTime _phaseStart;
    private DateTime _lastAction;
    private SaddleStack? _moving;
    private bool _menuAsked;
    private int _bagBefore;
    private int _moves;
    private bool _openedByUs;

    public SaddlebagFetch(ISaddlebagWorld world, Func<uint, string> nameOf)
    {
        _world = world;
        _nameOf = nameOf;
    }

    public SaddlebagFetchState State { get; private set; } = SaddlebagFetchState.Idle;
    public string Status { get; private set; } = string.Empty;
    public bool Busy => State is SaddlebagFetchState.Opening or SaddlebagFetchState.Taking or SaddlebagFetchState.Closing;

    /// <summary>Everything taken out, by item.</summary>
    public Dictionary<uint, int> Taken { get; } = new();

    public void Begin(IEnumerable<uint> items)
    {
        _items = items.ToHashSet();
        _refused.Clear();
        Taken.Clear();
        _moves = 0;
        _moving = null;
        var remembered = _items.Select(_world.Remembered).ToList();
        if (_items.Count == 0 || remembered.All(n => n is 0))
        {
            Finish("none of it in the saddlebag");
            return;
        }
        _openedByUs = !_world.IsOpen;
        if (_openedByUs)
            _world.Open();
        Status = "Opening the saddlebag";
        Enter(SaddlebagFetchState.Opening);
    }

    public void Cancel()
    {
        if (Busy)
            Enter(SaddlebagFetchState.Closing);
    }

    public SaddlebagFetchState Tick()
    {
        var now = _world.UtcNow;
        switch (State)
        {
            case SaddlebagFetchState.Opening:
                if (_world.IsOpen && _world.Stacks.Count > 0)
                    Enter(SaddlebagFetchState.Taking);
                else if (now - _phaseStart > OpenWait)
                {
                    // Open with nothing in it reads the same as not loaded: either way, nothing to take.
                    _world.Log(_world.IsOpen ? "The saddlebag is empty." : "The saddlebag did not open (not unlocked, or not here) — going on without it.");
                    Enter(SaddlebagFetchState.Closing);
                }
                break;
            case SaddlebagFetchState.Taking: TickTaking(now); break;
            case SaddlebagFetchState.Closing:
                if (!_openedByUs || !_world.IsOpen)
                {
                    Finish(Taken.Count == 0
                        ? "nothing taken from the saddlebag"
                        : "taken from the saddlebag: " + string.Join(", ", Taken.Select(t => $"{_nameOf(t.Key)} ×{t.Value}")));
                    break;
                }
                if (now - _lastAction > Pace * 3)
                {
                    _lastAction = now;
                    _world.Close();
                }
                if (now - _phaseStart > OpenWait)
                    Finish("the saddlebag would not close");
                break;
        }
        return State;
    }

    private void TickTaking(DateTime now)
    {
        if (!_world.IsOpen)
        {
            _world.Log("The saddlebag closed before everything was taken.");
            Enter(SaddlebagFetchState.Closing);
            return;
        }
        if (_moving is { } moving)
        {
            if (!_menuAsked)
            {
                _menuAsked = _world.OpenMenu(moving);
                if (!_menuAsked && now - _phaseStart > StepWait)
                    Refuse(moving, now, "its menu would not open");
                return;
            }
            if (_world.BagCount(moving.ItemId) > _bagBefore)
            {
                var got = _world.BagCount(moving.ItemId) - _bagBefore;
                Taken[moving.ItemId] = Taken.GetValueOrDefault(moving.ItemId) + got;
                _moves++;
                _moving = null;
                _lastAction = now;
                return;
            }
            if (!_clicked)
            {
                switch (_world.ClickRemoveAll())
                {
                    case SaddleClick.Clicked:
                        _clicked = true;
                        _phaseStart = now;
                        break;
                    case SaddleClick.Missing:
                        Refuse(moving, now, "its menu has no Remove All from Saddlebag");
                        break;
                    default:
                        if (now - _phaseStart > StepWait)
                            Refuse(moving, now, "its menu never opened");
                        break;
                }
                return;
            }
            if (now - _phaseStart > StepWait)
                Refuse(moving, now, "the game did not move it (a full bag?)");
            return;
        }

        if (now - _lastAction < Pace)
            return;
        var next = _world.Stacks.FirstOrDefault(s => _items.Contains(s.ItemId) && !_refused.Contains(s.ItemId));
        if (next.ItemId == 0 || _moves >= MaxMoves)
        {
            Enter(SaddlebagFetchState.Closing);
            return;
        }
        Status = $"Taking {_nameOf(next.ItemId)} ×{next.Quantity} out of the saddlebag";
        _moving = next;
        _menuAsked = false;
        _clicked = false;
        _bagBefore = _world.BagCount(next.ItemId);
        _phaseStart = now;
    }

    private bool _clicked;

    private void Refuse(SaddleStack stack, DateTime now, string why)
    {
        _world.Log($"{_nameOf(stack.ItemId)} in the saddlebag: {why} — left there.");
        _refused.Add(stack.ItemId);
        _moving = null;
        _lastAction = now;
    }

    private void Enter(SaddlebagFetchState state)
    {
        State = state;
        _phaseStart = _world.UtcNow;
        _lastAction = default;
    }

    private void Finish(string why)
    {
        Status = why;
        State = SaddlebagFetchState.Done;
        _world.Log($"Saddlebag: {why}.");
    }
}
