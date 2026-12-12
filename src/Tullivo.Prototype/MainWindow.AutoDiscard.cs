using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Tullivo.Prototype;

public sealed partial class MainWindow
{
    private readonly NumericUpDown _discardInterval = new()
    {
        Minimum = 100, Maximum = 5000, Increment = 50, Value = 250,
        FormatString = "0", Width = 150
    };
    private readonly DispatcherTimer _discardTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private long _discardHeldSince;
    private long? _discardVisibleSince;
    private bool _autoDiscardAdvancing;

    private void StartDiscardHold()
    {
        StopDiscardHold();
        int previous = _index;
        Mark(Decision.Discard);
        // A tap keeps the existing behavior. Holding only repeats when advancing.
        if (_index == previous || _advance.IsChecked != true) return;
        _discardHeldSince = Stopwatch.GetTimestamp();
        _discardTimer.Start();
    }

    private void StopDiscardHold()
    {
        _discardTimer.Stop();
        _discardVisibleSince = null;
    }

    private void TickDiscardHold() => TickDiscardHold(Stopwatch.GetTimestamp());

    private void TickDiscardHold(long now)
    {
        if (!_discardTimer.IsEnabled) return;
        if (_closing || !_down.Contains(Key.D) || !ReviewShortcutsAvailable
            || _advance.IsChecked != true || _index < 0)
        {
            StopDiscardHold();
            return;
        }
        // Loading time never counts toward the opportunity to inspect this capture.
        if (_waitingPhoto || _waitingVideo) { _discardVisibleSince = null; return; }
        if (_message.IsVisible || (_items[_index].IsVideo
                ? _activeSlot?.OutputEvents is not > 0
                : _image.Source is null))
        {
            StopDiscardHold();
            return;
        }
        _discardVisibleSince ??= now;
        var interval = Math.Clamp((double)(_discardInterval.Value ?? 250), 100, 5000);
        if (Stopwatch.GetElapsedTime(_discardHeldSince, now).TotalMilliseconds < 1000
            || Stopwatch.GetElapsedTime(_discardVisibleSince.Value, now).TotalMilliseconds < interval) return;

        int previous = _index;
        _autoDiscardAdvancing = true;
        try { Mark(Decision.Discard); }
        finally { _autoDiscardAdvancing = false; }
        _discardVisibleSince = null;
        if (_index == previous) StopDiscardHold();
    }

    private async Task CheckDiscardHoldAsync()
    {
        var original = _items.Take(5).Select(item => item.Decision).ToArray();
        void KeyEvent(Key key, bool down) => _open.RaiseEvent(new KeyEventArgs
            { RoutedEvent = down ? KeyDownEvent : KeyUpEvent, Key = key });
        try
        {
            _advance.IsChecked = true;
            Show(0);
            KeyEvent(Key.D, true);
            if (_index != 1) throw new Exception("A D tap did not immediately discard and advance.");
            KeyEvent(Key.D, true); // OS repeat must not bypass the hold delay.
            // A timer callback can arrive late on a busy PC. Drive the same
            // handler with exact monotonic times to test the lower bounds.
            TickDiscardHold(_discardHeldSince);
            TickDiscardHold(_discardHeldSince + Stopwatch.Frequency * 999 / 1000);
            if (_index != 1) throw new Exception("Holding D discarded before one second.");
            var deadline = Stopwatch.StartNew();
            while (_index == 1 && deadline.ElapsedMilliseconds < 2500) await Task.Delay(10);
            if (_index != 2 || _items[1].Decision != Decision.Discard)
                throw new Exception("Holding D did not start automatic discards.");
            var pending = _items[2].Decision;
            KeyEvent(Key.D, false);
            await Task.Delay(350);
            if (_index != 2 || _items[2].Decision != pending)
                throw new Exception("Releasing D did not preserve the displayed capture.");

            Show(0);
            _discardInterval.Value = 500;
            KeyEvent(Key.D, true);
            // Drive the clock past startup to isolate loading and per-image dwell.
            _discardHeldSince = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 2;
            _waitingPhoto = true;
            _discardVisibleSince = Stopwatch.GetTimestamp() - Stopwatch.Frequency;
            TickDiscardHold();
            if (_index != 1 || _discardVisibleSince is not null)
                throw new Exception("Loading time counted toward auto-discard.");
            _waitingPhoto = false;
            DisplayPhoto(false);
            var displayed = Stopwatch.GetTimestamp();
            TickDiscardHold(displayed);
            TickDiscardHold(displayed + Stopwatch.Frequency * 499 / 1000);
            if (_index != 1) throw new Exception("Configured 500 ms dwell was ignored.");
            deadline.Restart();
            while (_index == 1 && deadline.ElapsedMilliseconds < 2500) await Task.Delay(10);
            if (_index != 2) throw new Exception("Configured dwell did not advance.");
            KeyEvent(Key.LeftShift, true);
            KeyEvent(Key.D, false);
            KeyEvent(Key.LeftShift, false);
            if (_discardTimer.IsEnabled) throw new Exception("Left Shift did not stop hold-to-discard.");

            _advance.IsChecked = false;
            Show(0);
            KeyEvent(Key.D, true);
            if (_discardTimer.IsEnabled || _index != 0)
                throw new Exception("Hold-to-discard ignored disabled advance.");
            KeyEvent(Key.D, false);
        }
        finally
        {
            StopDiscardHold();
            _down.Clear();
            _advance.IsChecked = true;
            _discardInterval.Value = 250;
            for (int i = 0; i < original.Length; i++) SetDecision(_items[i], original[i]);
            Show(0);
        }
    }
}
