using System;
using System.Linq;
using System.Text.RegularExpressions;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Books;
using NzbDrone.Core.History;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications
{
    // Full sets (2026-12-29): a set that names no volumes ("Series (2019-2020)") may be taken for a missing volume
    // while other volumes are on disk (PackFillRule), but only once: if it did not hold the volume the first time,
    // it never will. Only a download that finished counts; a dead post says nothing about what the set holds.
    public class RepeatedFullSetSpecification : IDecisionEngineSpecification
    {
        private readonly IHistoryService _historyService;
        private readonly Logger _logger;

        public RepeatedFullSetSpecification(IHistoryService historyService, Logger logger)
        {
            _historyService = historyService;
            _logger = logger;
        }

        public SpecificationPriority Priority => SpecificationPriority.Database;
        public RejectionType Type => RejectionType.Permanent;

        public Decision IsSatisfiedBy(RemoteBook subject, SearchCriteriaBase searchCriteria)
        {
            if (!PackFillRule.IsUnnumberedSet(subject.ParsedBookInfo) ||
                !PackFillRule.FillsMissingVolume(subject) ||
                !subject.Books.Any(b => HasFile(b, subject.MediaType)))
            {
                return Decision.Accept();
            }

            var title = LettersAndDigits(subject.Release?.Title);
            var hash = (subject.Release as TorrentInfo)?.InfoHash;

            var history = _historyService.GetByAuthor(subject.Author.Id, null);
            var finished = history
                .Where(h => h.EventType == EntityHistoryEventType.BookFileImported || h.EventType == EntityHistoryEventType.BookImportIncomplete)
                .Select(h => h.DownloadId)
                .Where(id => id.IsNotNullOrWhiteSpace())
                .ToHashSet();

            var grabbedBefore = history
                .Where(h => h.EventType == EntityHistoryEventType.Grabbed && finished.Contains(h.DownloadId) && HistoryService.MediaTypeOf(h) == subject.MediaType)
                .Any(h => (title.IsNotNullOrWhiteSpace() && LettersAndDigits(h.SourceTitle) == title) ||
                          (hash.IsNotNullOrWhiteSpace() && string.Equals(h.DownloadId, hash, StringComparison.OrdinalIgnoreCase)));

            if (grabbedBefore)
            {
                _logger.Debug("Full set was grabbed before and names no volumes, not taking it again");
                return Decision.Reject("Full set was already grabbed once");
            }

            return Decision.Accept();
        }

        private static bool HasFile(Book book, MediaType mediaType)
        {
            return book.EditionOf(mediaType)?.BookFiles?.Value?.Any() == true;
        }

        // Indexers re-punctuate the same post, as AlreadyImportedSpecification.
        private static string LettersAndDigits(string title)
        {
            return Regex.Replace(title ?? string.Empty, @"[^\p{L}\p{N}]+", string.Empty).ToLowerInvariant();
        }
    }
}
