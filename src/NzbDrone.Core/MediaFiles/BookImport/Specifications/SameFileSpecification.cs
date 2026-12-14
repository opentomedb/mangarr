using System;
using System.Linq;
using NLog;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.MediaFiles.BookImport.Specifications
{
    public class SameFileSpecification : IImportDecisionEngineSpecification<LocalBook>
    {
        // Queue logic (CompletedDownloadService, TrackedDownloadService) reads this message back: a pack's file the
        // library already holds at the same size is delivered, not failed.
        public const string SameFilesizeMessage = "Has the same filesize as existing file";

        private readonly Logger _logger;

        public SameFileSpecification(Logger logger)
        {
            _logger = logger;
        }

        public static bool IsSameFileRejection(string message)
        {
            return message != null && message.StartsWith(SameFilesizeMessage, StringComparison.OrdinalIgnoreCase);
        }

        public Decision IsSatisfiedBy(LocalBook localBook, DownloadClientItem downloadClientItem)
        {
            // Light novels (2026-09): the files of the edition this file is imported to (see UpgradeSpecification).
            var bookFiles = localBook.Edition?.BookFiles?.Value;

            if (bookFiles == null || !bookFiles.Any())
            {
                _logger.Debug("No existing book file, skipping");
                return Decision.Accept();
            }

            foreach (var bookFile in bookFiles)
            {
                if (bookFile == null)
                {
                    var book = localBook.Book;
                    _logger.Trace("Unable to get book file details from the DB. BookId: {0}", book.Id);

                    return Decision.Accept();
                }

                if (bookFile.Size == localBook.Size)
                {
                    _logger.Debug("'{0}' Has the same filesize as existing file", localBook.Path);
                    return Decision.Reject(SameFilesizeMessage);
                }
            }

            return Decision.Accept();
        }
    }
}
