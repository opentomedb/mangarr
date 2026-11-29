using System;
using NzbDrone.Common.Disk;

namespace NzbDrone.Core.MediaCover
{
    public interface ICoverExistsSpecification
    {
        bool AlreadyExists(DateTime? serverModifiedDate, long? serverContentLength, string localPath, string url);
    }

    public class CoverAlreadyExistsSpecification : ICoverExistsSpecification
    {
        private readonly IDiskProvider _diskProvider;

        public CoverAlreadyExistsSpecification(IDiskProvider diskProvider)
        {
            _diskProvider = diskProvider;
        }

        public bool AlreadyExists(DateTime? serverModifiedDate, long? serverContentLength, string localPath, string url)
        {
            if (!_diskProvider.FileExists(localPath))
            {
                return false;
            }

            if (serverContentLength.HasValue && serverContentLength.Value > 0)
            {
                var fileSize = _diskProvider.GetFileSize(localPath);

                return fileSize == serverContentLength;
            }

            if (serverModifiedDate.HasValue)
            {
                DateTime? lastModifiedLocal = _diskProvider.FileGetLastWrite(localPath);

                return lastModifiedLocal.Value.ToUniversalTime() == serverModifiedDate.Value.ToUniversalTime();
            }

            // A server that offers nothing to compare cannot say the file changed (beta.9, 2026-11-28): archive.org,
            // which serves about half of Open Library's covers, answers chunked with no Last-Modified, so the cover
            // was downloaded again on every refresh. The stored download recorded the URL it came from in
            // `<cover>.source`; the file is current when it came from this URL. Another URL (the 500 px -L variant
            // moved to the original), or no record (stored before beta.9), downloads once more.
            var sourcePath = localPath + ".source";

            return _diskProvider.FileExists(sourcePath) && _diskProvider.ReadAllText(sourcePath) == url;
        }
    }
}
