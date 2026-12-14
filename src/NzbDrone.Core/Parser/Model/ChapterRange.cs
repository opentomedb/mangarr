namespace NzbDrone.Core.Parser.Model
{
    // Volumes built from chapter packs (2026-10-21): the chapters a chapter release carries
    // ("Series c001-073 (Digital)" = 1-73; a single chapter has Start == End). IsDigital = the
    // title says "(Digital)"; IsScanlation = it says scan / scans / scanlation.
    public class ChapterRange
    {
        public double Start { get; set; }
        public double End { get; set; }
        public bool IsDigital { get; set; }
        public bool IsScanlation { get; set; }

        // Bare chapter ranges (2026-12-09): read from a range with no chapter token ("Series 001-166
        // (Digital)"). Such a range may as well be volumes; ParsingService.GetBooks keeps it only where
        // it cannot be.
        public bool Bare { get; set; }

        public override string ToString()
        {
            return Start == End
                ? $"chapter {MangaVolumeParser.Format(Start)}"
                : $"chapters {MangaVolumeParser.Format(Start)}-{MangaVolumeParser.Format(End)}";
        }
    }
}
