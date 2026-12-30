namespace NzbDrone.Core.MetadataSource.Gcd
{
    // A volume numbered between two whole ones ("4.5"): a row of the artifact's volumes_special.
    public class GcdSideVolume
    {
        public double VolumeNumber { get; set; }
        public string Title { get; set; }
        public string ReleaseDate { get; set; }
        public string Isbn13 { get; set; }
        public int? PageCount { get; set; }
    }
}
