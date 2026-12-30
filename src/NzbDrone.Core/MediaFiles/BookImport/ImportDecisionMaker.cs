using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using NLog;
using NzbDrone.Common;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Instrumentation.Extensions;
using NzbDrone.Common.Localization;
using NzbDrone.Core.Books;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.Download;
using NzbDrone.Core.MediaFiles.BookImport.Aggregation;
using NzbDrone.Core.MediaFiles.BookImport.Identification;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.RootFolders;

namespace NzbDrone.Core.MediaFiles.BookImport
{
    public interface IMakeImportDecision
    {
        List<ImportDecision<LocalBook>> GetImportDecisions(List<IFileInfo> musicFiles, IdentificationOverrides idOverrides, ImportDecisionMakerInfo itemInfo, ImportDecisionMakerConfig config);
    }

    public class IdentificationOverrides
    {
        public Author Author { get; set; }
        public Book Book { get; set; }
        public Edition Edition { get; set; }
    }

    public class ImportDecisionMakerInfo
    {
        public DownloadClientItem DownloadClientItem { get; set; }
        public ParsedBookInfo ParsedBookInfo { get; set; }
    }

    public class ImportDecisionMakerConfig
    {
        public FilterFilesType Filter { get; set; }
        public bool NewDownload { get; set; }
        public bool SingleRelease { get; set; }
        public bool IncludeExisting { get; set; }
        public bool AddNewAuthors { get; set; }
        public bool KeepAllEditions { get; set; }
    }

    public class ImportDecisionMaker : IMakeImportDecision
    {
        private const string NoSimilarVolumeTemplate = "Couldn't find similar volume for {0}";

        private readonly IEnumerable<IImportDecisionEngineSpecification<LocalBook>> _trackSpecifications;
        private readonly IEnumerable<IImportDecisionEngineSpecification<LocalEdition>> _bookSpecifications;
        private readonly IMediaFileService _mediaFileService;
        private readonly IMetadataTagService _metadataTagService;
        private readonly IAugmentingService _augmentingService;
        private readonly IIdentificationService _identificationService;
        private readonly IRootFolderService _rootFolderService;
        private readonly IQualityProfileService _qualityProfileService;
        private readonly Logger _logger;

        public ImportDecisionMaker(IEnumerable<IImportDecisionEngineSpecification<LocalBook>> trackSpecifications,
                                   IEnumerable<IImportDecisionEngineSpecification<LocalEdition>> bookSpecifications,
                                   IMediaFileService mediaFileService,
                                   IMetadataTagService metadataTagService,
                                   IAugmentingService augmentingService,
                                   IIdentificationService identificationService,
                                   IRootFolderService rootFolderService,
                                   IQualityProfileService qualityProfileService,
                                   Logger logger)
        {
            _trackSpecifications = trackSpecifications;
            _bookSpecifications = bookSpecifications;
            _mediaFileService = mediaFileService;
            _metadataTagService = metadataTagService;
            _augmentingService = augmentingService;
            _identificationService = identificationService;
            _rootFolderService = rootFolderService;
            _qualityProfileService = qualityProfileService;
            _logger = logger;
        }

        public Tuple<List<LocalBook>, List<ImportDecision<LocalBook>>> GetLocalTracks(List<IFileInfo> musicFiles, DownloadClientItem downloadClientItem, ParsedBookInfo folderInfo, FilterFilesType filter)
        {
            var watch = new System.Diagnostics.Stopwatch();
            watch.Start();

            var files = _mediaFileService.FilterUnchangedFiles(musicFiles, filter);

            var localTracks = new List<LocalBook>();
            var decisions = new List<ImportDecision<LocalBook>>();

            _logger.Debug("Analyzing {0}/{1} files.", files.Count, musicFiles.Count);

            if (!files.Any())
            {
                return Tuple.Create(localTracks, decisions);
            }

            var trackedStandInGrades = TrackedStandInGrades(files, filter);

            ParsedBookInfo downloadClientItemInfo = null;

            if (downloadClientItem != null)
            {
                downloadClientItemInfo = Parser.Parser.ParseBookTitle(downloadClientItem.Title);
            }

            var i = 1;
            foreach (var file in files)
            {
                _logger.ProgressInfo("Reading file {0}/{1}", i++, files.Count);

                var fileTrackInfo = _metadataTagService.ReadTags(file);

                var localTrack = new LocalBook
                {
                    DownloadClientBookInfo = downloadClientItemInfo,
                    FolderTrackInfo = folderInfo,
                    Path = file.FullName,
                    Part = fileTrackInfo.TrackNumbers.Any() ? fileTrackInfo.TrackNumbers.First() : 1,
                    Size = file.Length,
                    Modified = file.LastWriteTimeUtc,
                    FileTrackInfo = fileTrackInfo,
                    AdditionalFile = false
                };

                try
                {
                    // TODO fix otherfiles?
                    _augmentingService.Augment(localTrack, true);

                    if (trackedStandInGrades.TryGetValue(localTrack.Path, out var tracked))
                    {
                        localTrack.Quality = tracked;
                    }

                    // An unlabelled fan translation (2026-12-29): only the pages inside say so. Downloads only: a
                    // rescan never turns a volume the library already has into a stand-in.
                    if (downloadClientItem != null &&
                        MediaTypes.OfExtension(Path.GetExtension(localTrack.Path)) == MediaType.Archive &&
                        !QualityParser.IsBuiltFromChapters(Path.GetFileName(localTrack.Path)) &&
                        FanTranslationPages.IsFanTranslation(localTrack.Path))
                    {
                        localTrack.Quality = new QualityModel(Quality.CbzFanTranslation) { QualityDetectionSource = QualityDetectionSource.Name };
                    }

                    localTracks.Add(localTrack);
                }
                catch (AugmentingFailedException)
                {
                    decisions.Add(new ImportDecision<LocalBook>(localTrack, new Rejection("Unable to parse file")));
                }
                catch (Exception e)
                {
                    _logger.Error(e, "Couldn't import file. {0}", localTrack.Path);

                    decisions.Add(new ImportDecision<LocalBook>(localTrack, new Rejection("Unexpected error processing file")));
                }
            }

            _logger.Debug($"Tags parsed for {files.Count} files in {watch.ElapsedMilliseconds}ms");

            return Tuple.Create(localTracks, decisions);
        }

        // Volumes built from chapter packs (2026-10-21): a rescan (a filtered pass over the library) re-reads a
        // tracked file once its size or time moved -- ComicInfo written into it after import does both -- and
        // grades it from its name. A built volume's library name no longer says "(Built from chapters", so its
        // tracked CBZ (chapters) grade stands; likewise a fan translation's (2026-11-05) tracked CBZ (fan
        // translation) grade once its name no longer says "(Fan translation". Any other tracked file is graded as before.
        private Dictionary<string, QualityModel> TrackedStandInGrades(List<IFileInfo> files, FilterFilesType filter)
        {
            if (filter == FilterFilesType.None)
            {
                return new Dictionary<string, QualityModel>();
            }

            // Only when every record at the path says so: a path tracked twice with different grades is left to
            // the name, as before.
            return (_mediaFileService.GetFileWithPath(files.Select(f => f.FullName).ToList()) ?? new List<BookFile>())
                .GroupBy(f => f.Path, PathEqualityComparer.Instance)
                .Where(g => UpgradableSpecification.IsStandIn(g.First().Quality) && g.All(f => f.Quality?.Quality == g.First().Quality.Quality))
                .ToDictionary(g => g.Key, g => g.First().Quality, PathEqualityComparer.Instance);
        }

        public List<ImportDecision<LocalBook>> GetImportDecisions(List<IFileInfo> musicFiles, IdentificationOverrides idOverrides, ImportDecisionMakerInfo itemInfo, ImportDecisionMakerConfig config)
        {
            idOverrides = idOverrides ?? new IdentificationOverrides();
            itemInfo = itemInfo ?? new ImportDecisionMakerInfo();

            var trackData = GetLocalTracks(musicFiles, itemInfo.DownloadClientItem, itemInfo.ParsedBookInfo, config.Filter);
            var localTracks = trackData.Item1;
            var decisions = trackData.Item2;

            localTracks.ForEach(x => x.ExistingFile = !config.NewDownload);

            // Volumes built from chapter packs (2026-10-22): identification re-augments the files it matches
            // (IdentificationService.ToLocalTrack), grading a rescanned built volume from its library name once
            // more -- live, the first refresh after import had turned every built volume into plain CBZ, so the
            // official volume no longer counted as an upgrade. A CBZ (chapters) grade decided above (the tracked
            // grade on a rescan, the built file's own name on a new download) stands after identification; so
            // does a CBZ (fan translation) grade (2026-11-05).
            var standInGrades = localTracks
                .Where(x => UpgradableSpecification.IsStandIn(x.Quality))
                .ToDictionary(x => x.Path, x => x.Quality, PathEqualityComparer.Instance);

            var releases = _identificationService.Identify(localTracks, idOverrides, config);

            // A pack that fills a missing volume (2026-11-30): a new download that resolves to several volumes
            // is a pack; its files are told so, and UpgradeSpecification keeps the siblings the library already
            // holds at equal quality. A rescan of the library resolves to many volumes too and marks nothing.
            var fromPack = config.NewDownload && releases.Where(r => r.Edition != null).Select(r => r.Edition.BookId).Distinct().Count() > 1;

            foreach (var release in releases)
            {
                // make sure the appropriate quality profile is set for the release author
                // in case it's a new author
                EnsureData(release);
                release.NewDownload = config.NewDownload;

                // LN PDF (2026-09-22): the quality read from a .pdf is the manga PDF (ReadPdf and the
                // extension map never see the author). Identification has named the author now, so a
                // light novel's PDF becomes Ebook PDF before any spec -- release or file -- reads it.
                foreach (var localTrack in release.LocalBooks)
                {
                    localTrack.FromPack = fromPack;

                    if (standInGrades.TryGetValue(localTrack.Path, out var standInGrade))
                    {
                        localTrack.Quality = standInGrade;
                    }

                    MediaTypes.RegradePdfForLibrary(localTrack.Quality, localTrack.Path, localTrack.Author?.Library);
                }

                var releaseDecision = GetDecision(release, itemInfo.DownloadClientItem);

                foreach (var localTrack in release.LocalBooks)
                {
                    if (releaseDecision.Approved)
                    {
                        decisions.AddIfNotNull(GetDecision(localTrack, itemInfo.DownloadClientItem));
                    }
                    else
                    {
                        decisions.Add(new ImportDecision<LocalBook>(localTrack, releaseDecision.Rejections.ToArray()));
                    }
                }
            }

            return decisions;
        }

        private void EnsureData(LocalEdition edition)
        {
            if (edition.Edition != null && edition.Edition.Book.Value.Author.Value.QualityProfileId == 0)
            {
                var rootFolder = _rootFolderService.GetBestRootFolder(edition.LocalBooks.First().Path);
                var qualityProfile = _qualityProfileService.Get(rootFolder.DefaultQualityProfileId);

                var author = edition.Edition.Book.Value.Author.Value;
                author.QualityProfileId = qualityProfile.Id;
                author.QualityProfile = qualityProfile;
            }
        }

        // Search spellings (2026-12-04): CompletedDownloadService reads this rejection (a file past the catalogue).
        public static bool IsNoSimilarVolumeRejection(string message)
        {
            return message != null && message.StartsWith("Couldn't find similar volume", StringComparison.OrdinalIgnoreCase);
        }

        private ImportDecision<LocalEdition> GetDecision(LocalEdition localEdition, DownloadClientItem downloadClientItem)
        {
            ImportDecision<LocalEdition> decision = null;

            if (localEdition.Edition == null)
            {
                decision = new ImportDecision<LocalEdition>(localEdition, new Rejection(new ServerText(NoSimilarVolumeTemplate, localEdition)));
            }
            else
            {
                var reasons = _bookSpecifications.Select(c => EvaluateSpec(c, localEdition, downloadClientItem))
                    .Where(c => c != null);

                decision = new ImportDecision<LocalEdition>(localEdition, reasons.ToArray());
            }

            if (decision == null)
            {
                _logger.Error("Unable to make a decision on {0}", localEdition);
            }
            else if (decision.Rejections.Any())
            {
                _logger.Debug("Book rejected for the following reasons: {0}", string.Join(", ", decision.Rejections));
            }
            else
            {
                _logger.Debug("Book accepted");
            }

            return decision;
        }

        private ImportDecision<LocalBook> GetDecision(LocalBook localBook, DownloadClientItem downloadClientItem)
        {
            ImportDecision<LocalBook> decision = null;

            if (localBook.Book == null)
            {
                decision = new ImportDecision<LocalBook>(localBook, new Rejection(new ServerText("Couldn't parse volume from: {0}", localBook.FileTrackInfo)));
            }
            else
            {
                var reasons = _trackSpecifications.Select(c => EvaluateSpec(c, localBook, downloadClientItem))
                    .Where(c => c != null);

                decision = new ImportDecision<LocalBook>(localBook, reasons.ToArray());
            }

            if (decision == null)
            {
                _logger.Error("Unable to make a decision on {0}", localBook.Path);
            }
            else if (decision.Rejections.Any())
            {
                _logger.Debug("File rejected for the following reasons: {0}", string.Join(", ", decision.Rejections));
            }
            else
            {
                _logger.Debug("File accepted");
            }

            return decision;
        }

        private Rejection EvaluateSpec<T>(IImportDecisionEngineSpecification<T> spec, T item, DownloadClientItem downloadClientItem)
        {
            try
            {
                var result = spec.IsSatisfiedBy(item, downloadClientItem);

                if (!result.Accepted)
                {
                    return new Rejection(result);
                }
            }
            catch (Exception e)
            {
                _logger.Error(e, "Couldn't evaluate decision on {0}", item);
                return new Rejection(new ServerText("{0}: {1}", spec.GetType().Name, e.Message));
            }

            return null;
        }
    }
}
