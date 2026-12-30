using System.Linq;
using NLog;
using NzbDrone.Core.Books;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications
{
    // Undated volumes (2026-12-29): a volume with no announced release is not wanted, so nothing is taken for it
    // from a feed, or from a series search that ran for its other volumes. A search the user started still may.
    public class NotAnnouncedSpecification : IDecisionEngineSpecification
    {
        private readonly IBookService _bookService;
        private readonly Logger _logger;

        public NotAnnouncedSpecification(IBookService bookService, Logger logger)
        {
            _bookService = bookService;
            _logger = logger;
        }

        public SpecificationPriority Priority => SpecificationPriority.Database;
        public RejectionType Type => RejectionType.Permanent;

        public Decision IsSatisfiedBy(RemoteBook subject, SearchCriteriaBase searchCriteria)
        {
            if (searchCriteria?.UserInvokedSearch == true || !subject.Books.Any() || subject.Books.Any(b => b.ReleaseDate.HasValue))
            {
                return Decision.Accept();
            }

            var volumes = _bookService.GetBooksByAuthor(subject.Author.Id);

            if (subject.Books.All(b => VolumeReleases.IsNotAnnounced(b, volumes, IsOnDisk(b))))
            {
                _logger.Debug("No release has been announced for {0}", string.Join(", ", subject.Books.Select(b => b.Title)));
                return Decision.Reject("Volume has no announced release date");
            }

            return Decision.Accept();
        }

        private static bool IsOnDisk(Book book)
        {
            return book.Editions?.Value?.Any(e => e.BookFiles?.Value?.Any() == true) == true;
        }
    }
}
