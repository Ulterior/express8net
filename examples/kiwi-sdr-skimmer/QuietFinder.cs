// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace KiwiSdrSkimmer;

/// <summary>Notices when a receiver brings no messages: it may have no antenna, or the band is closed.</summary>
internal sealed class QuietFinder
{
    private string _receiver = "";
    private int _empty;

    /// <summary>Takes the number of messages of a slot. Returns whether QuietSlots slots in a row had none.</summary>
    public bool Add(string receiver, int messages)
    {
        if (receiver != _receiver) (_receiver, _empty) = (receiver, 0);
        _empty = messages == 0 ? _empty + 1 : 0;
        if (_empty < QuietSlots) return false;
        _empty = 0;
        return true;
    }
}
