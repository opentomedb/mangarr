using NzbDrone.Core.Messaging.Commands;

namespace NzbDrone.Core.Books.Commands
{
    // Held-import retry (2026-12-21): a light novel is held from add until ImportExistingLightNovels
    // has run clean for it. When that first run fails (Audiobookshelf or Calibre unreachable) nothing
    // ran it again, and the entry stayed held, unsearched, until someone pressed Import Existing.
    // This hourly task queues the check again for every entry still held (TaskManager, Interval 60).
    public class RetryHeldLightNovelImportsCommand : Command
    {
    }
}
