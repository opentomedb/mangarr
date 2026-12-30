using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.ParserTests
{
    [TestFixture]
    public class MangaVolumeParserFixture : CoreTest
    {
        private static ParsedBookInfo Parse(string title)
        {
            var info = new ParsedBookInfo();
            MangaVolumeParser.ParseVolume(title, info);
            return info;
        }

        [TestCase("Zanzazan v01 (2022) (Digital) (XRA9276)", 1)]
        [TestCase("Sawblade Man Vol. 5 [CBZ]", 5)]
        [TestCase("Rook x Household Volume 12 (2023)", 12)]
        [TestCase("Furor v38", 38)]
        [TestCase("One Piece Vol.103", 103)]
        [TestCase("Lone Ascension Book 4", 4)]
        [TestCase("Lone Ascension Book 10", 10)]
        public void should_parse_single_volume(string title, int expected)
        {
            var info = Parse(title);
            info.VolumeNumber.Should().Be(expected);
            info.VolumeStart.Should().BeNull();
            info.VolumeEnd.Should().BeNull();
        }

        [TestCase("Zanzazan Volumes 1 to 13 (2023) (Digital)", 1, 13)]
        [TestCase("Sawblade Man Vol. 1-11 [CBZ]", 1, 11)]
        [TestCase("Rook x Household v01-v12 Complete", 1, 12)]
        [TestCase("Furor Volumes 1-41", 1, 41)]
        [TestCase("Lone Ascension Books 1-5 (Comic)", 1, 5)]
        [TestCase("Lone Ascension Books 1 to 5", 1, 5)]
        [TestCase("Sawblade Man v01―02", 1, 2)]   // U+2015 horizontal bar: any Unicode dash joins a range
        public void should_parse_volume_range(string title, int start, int end)
        {
            var info = Parse(title);
            info.VolumeStart.Should().Be(start);
            info.VolumeEnd.Should().Be(end);
            info.VolumeNumber.Should().BeNull();
        }

        // Side volumes (2026-12-29): a range may start or end on one; a year or date after it is no fraction.
        [TestCase("Blade Arc Online v01-11.5 (Digital)", 1, 11.5)]
        [TestCase("Blade Arc Online Volumes 1 to 4.5", 1, 4.5)]
        [TestCase("Blade Arc Online v7.5-11", 7.5, 11)]
        [TestCase("Blade Arc Online v04.5-v07.5", 4.5, 7.5)]
        [TestCase("Blade.Arc.Online.v01-12.2021.Digital", 1, 12)]
        [TestCase("Blade.Arc.Online.v01-12.10.2021.Digital", 1, 12)]
        public void should_parse_a_range_with_a_side_volume(string title, double start, double end)
        {
            var info = Parse(title);
            info.VolumeStart.Should().Be(start);
            info.VolumeEnd.Should().Be(end);
            info.VolumeNumber.Should().BeNull();
        }

        [TestCase("第5巻 ダンダダン")]
        public void should_parse_cjk_volume(string title)
        {
            Parse(title).VolumeNumber.Should().Be(5);
        }

        [TestCase("Some Random Book Title (2020)")]
        [TestCase("Author Name - A Novel")]
        [TestCase("The Manga Cookbook 2 (2020)")]
        [TestCase("Booklet 5 of the Collection")]
        [TestCase("Sample Saga Vol.１４ (Digital)")]
        [TestCase("Sample Saga v０１-０５ (Digital)")]
        [TestCase("Sample Saga Volumes １ to ５")]
        [TestCase("Sample Saga 第１４巻")]
        [TestCase("Sample Saga Vol. ١٤")]
        public void should_leave_volume_null_when_absent(string title)
        {
            var info = Parse(title);
            info.VolumeNumber.Should().BeNull();
            info.VolumeStart.Should().BeNull();
            info.VolumeEnd.Should().BeNull();
        }

        [TestCase("Sawblade Man - Vol 001", "Sawblade Man", 1)]
        [TestCase("Sawblade Man - Vol 016", "Sawblade Man", 16)]
        [TestCase("Zanzazan v03", "Zanzazan", 3)]
        [TestCase("Rook x Household Volume 12", "Rook x Household", 12)]
        [TestCase("Sawblade_Man_v01", "Sawblade Man", 1)]
        [TestCase("Furor.v38", "Furor", 38)]
        [TestCase("Sawblade Man, Vol. 2 by Tatsuki Fujimoto", "Sawblade Man", 2)]
        [TestCase("Gyo Vol.1 - Vol.2 (2003-2004) (VIZ Media LLC) by Junji Ito [ENG / CBZ]", "Gyo", 1)]
        [TestCase("Lone Ascension Book 4", "Lone Ascension", 4)]
        [TestCase("Lone Ascension Book 10", "Lone Ascension", 10)]
        public void should_parse_series_and_volume(string fileName, string expectedSeries, int expectedVolume)
        {
            MangaVolumeParser.TryParseSeriesVolume(fileName, out var series, out var volume).Should().BeTrue();
            series.Should().Be(expectedSeries);
            volume.Should().Be(expectedVolume);
        }

        [TestCase("Some Random Book Title")]
        [TestCase("Author Name - A Novel")]
        [TestCase("Sample Saga v１４.cbz")]
        [TestCase("Sample_Saga_Vol.١٤.cbz")]
        public void should_not_parse_series_volume_when_absent(string fileName)
        {
            MangaVolumeParser.TryParseSeriesVolume(fileName, out _, out _).Should().BeFalse();
        }

        [TestCase("Sawblade Man Vol. 3", 3)]
        [TestCase("Furor v38", 38)]
        [TestCase("Lone Ascension Book 5", 5)]
        [TestCase("Some Novel", 0)]
        [TestCase("The Manga Cookbook 2", 0)]
        [TestCase("Sample Saga Vol. １４", 0)]
        [TestCase("Sample Saga 第１４巻", 0)]
        [TestCase("", 0)]
        public void should_parse_single_volume_number(string text, int expected)
        {
            MangaVolumeParser.ParseSingleVolume(text).Should().Be(expected);
        }

        [TestCase("Furor Vol. 3.5 [CBZ]", 3.5)]
        [TestCase("Rook x Household v07.5 (2023)", 7.5)]
        [TestCase("One Piece Volume 10.5", 10.5)]
        public void should_parse_fractional_single_volume(string title, double expected)
        {
            var info = Parse(title);
            info.VolumeNumber.Should().Be(expected);
            info.VolumeStart.Should().BeNull();
            info.VolumeEnd.Should().BeNull();
        }

        // The .5 side-story volume must survive the file-name path (separator normalization must not
        // strip the decimal point) and must NOT collapse onto the whole volume (the old truncation bug).
        [TestCase("Furor - Vol 3.5", "Furor", 3.5)]
        [TestCase("Sawblade Man v07.5", "Sawblade Man", 7.5)]
        [TestCase("Fenland_Saga_v10.5", "Fenland Saga", 10.5)]
        public void should_parse_fractional_series_volume(string fileName, string expectedSeries, double expectedVolume)
        {
            MangaVolumeParser.TryParseSeriesVolume(fileName, out var series, out var volume).Should().BeTrue();
            series.Should().Be(expectedSeries);
            volume.Should().Be(expectedVolume);
        }

        [Test]
        public void fractional_and_whole_volume_are_distinct()
        {
            MangaVolumeParser.ParseSingleVolume("Furor Vol. 3").Should().Be(3);
            MangaVolumeParser.ParseSingleVolume("Furor Vol. 3.5").Should().Be(3.5);

            MangaVolumeParser.TryParseSeriesVolume("Furor - Vol 3", out _, out var whole).Should().BeTrue();
            MangaVolumeParser.TryParseSeriesVolume("Furor - Vol 3.5", out _, out var half).Should().BeTrue();
            whole.Should().Be(3);
            half.Should().Be(3.5);
        }

        // Publisher/format parentheticals must be stripped before matching a release's parsed
        // series to a library author, so "... (Light Novel)" still attributes to the series.
        [TestCase("Rokushin Tensa: Jobless Reincarnation (Light Novel)", "Rokushin Tensa: Jobless Reincarnation")]
        [TestCase("Majutsu Kaiten (Digital)", "Majutsu Kaiten")]
        [TestCase("Rook x Household (Omnibus) (2023)", "Rook x Household")]
        [TestCase("Sawblade Man", "Sawblade Man")]
        public void should_strip_parentheticals_for_matching(string input, string expected)
        {
            MangaVolumeParser.StripParentheticals(input).Should().Be(expected);
        }

        // TryParseSeries recognises the series name from BOTH single volumes and pack ranges,
        // so a whole-series pack release can be attributed to its series (the single-volume-only
        // TryParseSeriesVolume can't, which is why packs used to be rejected at the door).
        [TestCase("Zanzazan v03", "Zanzazan")]
        [TestCase("Sawblade Man Vol. 3", "Sawblade Man")]
        [TestCase("Zanzazan Volumes 1 to 13 (2023) (Digital)", "Zanzazan")]
        [TestCase("Sawblade Man Vol. 1-11 [CBZ]", "Sawblade Man")]
        [TestCase("Rook x Household v01-v12 Complete", "Rook x Household")]
        [TestCase("Furor Volumes 1-41", "Furor")]
        [TestCase("Lone Ascension Books 1 to 5", "Lone Ascension")]

        // Leading scene/format tags must be stripped so they don't poison the series name.
        [TestCase("[Manga] Kyoto Wraith v01", "Kyoto Wraith")]
        [TestCase("[danke-Empire] Furor Vol. 10", "Furor")]
        public void should_parse_series_from_single_or_pack(string title, string expectedSeries)
        {
            MangaVolumeParser.TryParseSeries(title, out var series).Should().BeTrue();
            series.Should().Be(expectedSeries);
        }

        [TestCase("Some Random Book Title")]
        [TestCase("Author Name - A Novel")]
        public void should_not_parse_series_when_no_volume_token(string title)
        {
            MangaVolumeParser.TryParseSeries(title, out _).Should().BeFalse();
        }

        // HasVolumeToken is the boolean used by the quality parser to default manga to CBZ; it
        // must be true for single volumes, fractional volumes, CJK, AND pack ranges, but false
        // for releases that carry no volume token at all.
        [TestCase("Majutsu Kaiten v25 (2025)")]
        [TestCase("Fiend Hunter Vol. 23 (2021)")]
        [TestCase("Furor Vol. 3.5 [CBZ]")]
        [TestCase("第5巻 ダンダダン")]
        [TestCase("Zanzazan Volumes 1 to 13 (2023)")]
        [TestCase("Rook x Household v01-v12 Complete")]
        [TestCase("Lone Ascension Book 4")]
        public void should_detect_volume_token(string title)
        {
            MangaVolumeParser.HasVolumeToken(title).Should().BeTrue();
        }

        [TestCase("Some Random Audiobook Without Format Tag (2016)")]
        [TestCase("The Manga Cookbook 2 (2020)")]
        [TestCase("")]
        public void should_not_detect_volume_token_when_absent(string title)
        {
            MangaVolumeParser.HasVolumeToken(title).Should().BeFalse();
        }

        [TestCase("Tensei Shitara Slime Datta Ken / That Time I Got Reborn as a Puddle", "Tensei Shitara Slime Datta Ken", "That Time I Got Reborn as a Puddle")]
        [TestCase("Kekkon suru tte, Hontou desu ka | 365 Days to the Harvest", "Kekkon suru tte, Hontou desu ka", "365 Days to the Harvest")]
        public void should_expand_dual_titles_to_both_halves(string series, string first, string second)
        {
            var readings = MangaVolumeParser.ExpandDualTitles(series);

            readings.Should().ContainInOrder(series, first, second);
        }

        [TestCase("Kyoto Wraith - re")]
        [TestCase("Rook x Household")]
        [TestCase("Re:DAWN -Starting Life in Another World-")]
        public void should_not_split_ordinary_series_names(string series)
        {
            MangaVolumeParser.ExpandDualTitles(series).Should().Equal(series);
        }

        // Final review (2026-12-09): the contents of a leading bracket are a series candidate only when no name
        // stands before the volume ("[Hoshi No Uta] v13": the bracket IS the series). Where one does, the
        // bracket is a tag, or the lead of another work's name ("[Hoshi No Uta] Encore v02"), and is not offered.
        [Test]
        public void should_offer_leading_bracket_contents_only_when_no_name_stands_before_the_volume()
        {
            MangaVolumeParser.GetSeriesCandidates("[Manga] Kyoto Wraith v01 (2015)")
                .Should().Equal("Kyoto Wraith");

            MangaVolumeParser.GetSeriesCandidates("[Hoshi No Uta] Encore v02 (2026) (Digital) (ShelfLife)")
                .Should().Equal("Encore");

            MangaVolumeParser.GetSeriesCandidates("[Hoshi No Uta] v13 (2026) (Digital) (ShelfLife)")
                .Should().Equal("Hoshi No Uta");

            // A tag before the volume is no name: the bracket is still offered, last.
            MangaVolumeParser.GetSeriesCandidates("[Hoshi No Uta] - (2026) v13 (Digital) (ShelfLife)")
                .Last().Should().Be("Hoshi No Uta");
        }

        // The same for a tokenless batch: the bracket is the series only when the tags leave no other name.
        [Test]
        public void should_offer_leading_bracket_contents_of_a_batch_only_when_the_title_names_nothing_else()
        {
            MangaVolumeParser.GetBatchSeriesCandidates("[Hoshi No Uta] Encore (2020-2026) (Digital) (ShelfLife)")
                .Should().Equal("Encore");

            MangaVolumeParser.GetBatchSeriesCandidates("[Hoshi No Uta] (2020-2026) (Digital) (ShelfLife)")
                .Should().Equal("Hoshi No Uta");
        }

        // The dotted usenet spelling of the same name: the bracketed series is still the last candidate.
        [Test]
        public void should_offer_dotted_leading_bracket_contents_as_last_series_candidate()
        {
            MangaVolumeParser.GetSeriesCandidates("[Hoshi.No.Uta].v13.[2026].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost")
                .Last().Should().Be("Hoshi No Uta");
        }

        [Test]
        public void should_offer_dual_title_halves_for_tokenless_batches()
        {
            MangaVolumeParser.GetBatchSeriesCandidates("Tensei Shitara Slime Datta Ken / That Time I Got Reborn as a Puddle (Digital) (danke-Empire)")
                .Should().Equal(
                    "Tensei Shitara Slime Datta Ken / That Time I Got Reborn as a Puddle",
                    "Tensei Shitara Slime Datta Ken",
                    "That Time I Got Reborn as a Puddle");
        }
    }
}
