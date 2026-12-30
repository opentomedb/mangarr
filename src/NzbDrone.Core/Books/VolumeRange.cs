namespace NzbDrone.Core.Books
{
    // What a written range ("v01-12", "Books 1-3") promises: its whole volumes. A side volume between two of them
    // (4.5) is seldom inside, so only a range that starts or ends on it names it. Were it mapped, a missing 4.5
    // would have such a pack grabbed again and again, and an audiobook of 1-5 would mark it covered (2026-12-29).
    // A pack that does hold one still files it: import goes by the file's own number.
    public static class VolumeRange
    {
        public static bool Covers(double from, double to, double volume)
        {
            return volume >= from && volume <= to && (!IsSide(volume) || volume == from || volume == to);
        }

        public static bool IsSide(double volume)
        {
            return volume % 1 != 0;
        }
    }
}
