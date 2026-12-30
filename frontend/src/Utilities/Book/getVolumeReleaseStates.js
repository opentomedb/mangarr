import isVolumeReleased from './isVolumeReleased';

export const RELEASED = 'released';
export const UPCOMING = 'upcoming';
export const UNKNOWN = 'unknown';
export const NOT_ANNOUNCED = 'notAnnounced';

// Every volume's release state, by book id. The rule for a volume without a date is the server's
// (NzbDrone.Core/Books/VolumeReleases.cs, which decides what is searched): released when a later volume
// is out, or when the series is finished and has no dates at all. A volume on disk is out as well. Of the
// rest, one after the last dated volume is not announced; any other date is just unknown. Side volumes (4.5) are
// no evidence for the others.
export default function getVolumeReleaseStates(books, status, idsWithFiles) {
  const dated = books.filter((book) => book.releaseDate && Number.isInteger(book.volumeNumber));
  const lastDated = Math.max(...dated.map((book) => book.volumeNumber));
  const lastReleased = Math.max(...dated.filter((book) => isVolumeReleased(book.releaseDate)).map((book) => book.volumeNumber));
  const undatedSeriesIsOut = !dated.length && status === 'ended';

  return books.reduce((acc, { id, releaseDate, volumeNumber }) => {
    if (releaseDate) {
      acc[id] = isVolumeReleased(releaseDate) ? RELEASED : UPCOMING;
    } else if (idsWithFiles.has(id) || undatedSeriesIsOut || volumeNumber < lastReleased) {
      acc[id] = RELEASED;
    } else {
      acc[id] = dated.length && volumeNumber > lastDated ? NOT_ANNOUNCED : UNKNOWN;
    }

    return acc;
  }, {});
}
