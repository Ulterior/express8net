// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace KiwiSdrSkimmer;

/// <summary>Finds out how late the audio of a receiver arrives. The stations send at the right time, most of them, so it is the
/// median of their time offsets.</summary>
internal sealed class DelayFinder
{
    private readonly Queue<double> _late = new();
    private string _receiver = "";
    private int _empty;

    /// <summary>Takes the time offsets of the messages of a slot, in s. Returns the new delay, or null to keep it.</summary>
    /// <param name="receiver">Its label.</param>
    /// <param name="delay">What was already corrected in this slot.</param>
    /// <param name="offsets">Of the messages, without the expected ones: those are looked for where the station was before, so they tell nothing
    /// new.</param>
    /// <param name="expected">Number of these.</param>
    public double? Add(string receiver, double delay, IReadOnlyCollection<double> offsets, int expected = 0)
    {
        if (receiver != _receiver)
        {
            (_receiver, _empty) = (receiver, 0);
            _late.Clear();
        }
        foreach (double offset in offsets) _late.Enqueue(delay + offset);
        while (_late.Count > DelayKeep) _late.Dequeue();
        _empty = offsets.Count + expected > 0 ? 0 : _empty + 1;
        if (_late.Count < DelayMessages)
        {
            if (_empty < DelayEmpty) return null;
            _empty = 0;
            return delay > 0 ? 0 : DelayGuess;
        }
        double[] sorted = [.. _late.Order()];
        double median = 0.5*(sorted[sorted.Length/2] + sorted[(sorted.Length - 1)/2]);
        return Math.Abs(median - delay) < DelayStep ? null : median;
    }
}
