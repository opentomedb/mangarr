using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.ParserTests
{
    // Volumes built from chapter packs (2026-10-21): a chapter release ("Series c001-073
    // (Digital)") parses to its chapter range; any volume token, or a "Chapter N" that is part of
    // the series' own name, means it is not one.
    [TestFixture]
    public class ChapterReleaseParserFixture : CoreTest
    {
        private static readonly string[] NoAliases = new string[0];

        [TestCase("Weddingvenom c001-073 (Digital) (empyrealarrow)", "Weddingvenom", "en", 1, 73)]
        [TestCase("Weddingvenom c074 (Digital) (empyrealarrow)", "Weddingvenom", "en", 74, 74)]
        [TestCase("Weddingvenom c073.5 (Digital) (empyrealarrow)", "Weddingvenom", "en", 73.5, 73.5)]
        [TestCase("Series Ch. 1-73 (Digital)", "Series", "en", 1, 73)]
        [TestCase("Series Chapters 1-73 (Digital)", "Series", "en", 1, 73)]
        [TestCase("Série Chapitre 12 (Digital)", "Série", "fr", 12, 12)]
        [TestCase("Serie Kapitel 12 (Digital)", "Serie", "de", 12, 12)]
        [TestCase("シリーズ 第12話 (Digital)", "シリーズ", "ja", 12, 12)]
        [TestCase("시리즈 12화 (Digital)", "시리즈", "ko", 12, 12)]
        [TestCase("系列 第12话 (Digital)", "系列", "zh", 12, 12)]
        [TestCase("系列 第12回 (Digital)", "系列", "zh", 12, 12)]
        public void chapter_release_parses_its_range(string title, string series, string language, double start, double end)
        {
            var range = ChapterReleaseParser.ParseTitle(title, series, NoAliases, language);

            range.Should().NotBeNull();
            range.Start.Should().Be(start);
            range.End.Should().Be(end);
            range.IsDigital.Should().BeTrue();
            range.IsScanlation.Should().BeFalse();
        }

        [TestCase("Weddingvenom c001-042 as v01-v05 + c043-058 (Digital-Compilation) (empyrealarrow)", "Weddingvenom")]
        [TestCase("Series v05 (Digital)", "Series")]
        [TestCase("Re DAWN Starting Life in Another World Chapter 4 The Sanctuary and the Witch of Greed (Digital)", "Re:DAWN -Starting Life in Another World- Chapter 4: The Sanctuary and the Witch of Greed")]
        [TestCase("Series (C102) (Digital)", "Series")]
        [TestCase("Series Chapter １２ (Digital)", "Series")]
        [TestCase("Series c００１-０４２ (Digital)", "Series")]
        [TestCase("Series Ch. ١٢ (Digital)", "Series")]
        public void not_a_chapter_release(string title, string series)
        {
            ChapterReleaseParser.ParseTitle(title, series, NoAliases, "en").Should().BeNull();
        }

        // A market's chapter token with digits of another script names no chapter either (the
        // invariant number parse cannot read them; the title must not fail the whole parse).
        [TestCase("シリーズ 第１２話 (Digital)", "シリーズ", "ja")]
        [TestCase("Série Chapitre １２ (Digital)", "Série", "fr")]
        [TestCase("시리즈 １２화 (Digital)", "시리즈", "ko")]
        public void other_script_digits_are_not_a_chapter(string title, string series, string language)
        {
            ChapterReleaseParser.ParseTitle(title, series, NoAliases, language).Should().BeNull();
        }

        // A market's own volume token is never a chapter.
        [TestCase("시리즈 3권 (Digital)", "시리즈", "ko")]
        [TestCase("系列 第3集 (Digital)", "系列", "zh")]
        [TestCase("シリーズ 第3巻 (Digital)", "シリーズ", "ja")]
        public void edition_volume_token_is_not_a_chapter(string title, string series, string language)
        {
            ChapterReleaseParser.ParseTitle(title, series, NoAliases, language).Should().BeNull();
        }

        // The alias leads, but the rest is another arc's "Chapter 3", not this series' chapters.
        [Test]
        public void another_arc_behind_an_alias_is_not_a_chapter_release()
        {
            ChapterReleaseParser.ParseTitle("Series Chapter 3 Other Arc (Digital)", "Series Chapter 2 Arc", new[] { "Series" }, "en")
                .Should().BeNull();
        }

        [Test]
        public void another_arc_behind_an_alias_is_not_attributed_as_chapters()
        {
            var author = new Author { Metadata = new AuthorMetadata { Name = "Series Chapter 2 Arc", Aliases = new List<string> { "Series" } } };

            var result = Parser.Parser.ParseBookTitleWithSearchCriteria("Series Chapter 3 Other Arc (Digital)", author, new List<Book>());

            (result?.ChapterRange).Should().BeNull();
        }

        // A volume-tokened compilation stays with the volume bridge, exactly as before: its series text
        // before the first volume token ("Weddingvenom c001-042 as") matches no series, so it is rejected
        // there and never reaches the chapter bridge.
        [Test]
        public void chapter_compilation_with_volume_range_never_takes_the_chapter_path()
        {
            var title = "Weddingvenom c001-042 as v01-v05 + c043-058 (Digital-Compilation) (empyrealarrow)";
            var parsed = new NzbDrone.Core.Parser.Model.ParsedBookInfo();
            MangaVolumeParser.ParseVolume(title, parsed);

            parsed.VolumeStart.Should().Be(1);
            parsed.VolumeEnd.Should().Be(5);
            Parser.Parser.ParseBookTitleWithSearchCriteria(title, new Author { Name = "Weddingvenom" }, new List<Book>()).Should().BeNull();
        }

        [Test]
        public void an_alias_with_its_own_chapter_number_is_stripped_too()
        {
            ChapterReleaseParser.ParseTitle("ReDAWN Chapter 4 (Digital)", "Re:DAWN -Starting Life in Another World- Chapter 4: The Sanctuary and the Witch of Greed", new[] { "ReDAWN Chapter 4" }, "en")
                .Should().BeNull();
        }

        [Test]
        public void scans_are_flagged_as_scanlation()
        {
            var range = ChapterReleaseParser.ParseTitle("Series c010 (Digital) (scans)", "Series", NoAliases, "en");

            range.Should().NotBeNull();
            range.IsDigital.Should().BeTrue();
            range.IsScanlation.Should().BeTrue();
        }

        [Test]
        public void a_web_release_is_not_digital()
        {
            var range = ChapterReleaseParser.ParseTitle("Series c010 (web)", "Series", NoAliases, "en");

            range.Should().NotBeNull();
            range.Start.Should().Be(10);
            range.IsDigital.Should().BeFalse();
        }

        [TestCase("Weddingvenom c072 (Digital) (empyrealarrow).cbz", 72)]
        [TestCase("Weddingvenom c073.5 (Digital) (empyrealarrow).cbz", 73.5)]
        [TestCase("Re DAWN Starting Life in Another World Chapter 4 The Sanctuary c010 (Digital).cbz", 10)]
        [TestCase("Series c010-010 (Digital).cbz", 10)]
        public void chapter_file_parses_its_number(string fileName, double expected)
        {
            ChapterReleaseParser.ParseFile(fileName, "en").Should().Be(expected);
        }

        [Test]
        public void edition_chapter_file_parses_its_number()
        {
            ChapterReleaseParser.ParseFile("Série Chapitre 12.cbz", "fr").Should().Be(12);
        }

        [TestCase("Series v09.cbz")]
        [TestCase("Series v09 c072.cbz")]
        [TestCase("Series.cbz")]
        [TestCase("Series c001-006 (Digital).cbz")]
        [TestCase("Series Chapters 1-6.cbz")]
        public void volume_tokenless_or_ranged_file_has_no_chapter(string fileName)
        {
            ChapterReleaseParser.ParseFile(fileName, "en").Should().BeNull();
        }

        // Chapter files that carry the chapter's own title (2026-12-09): the title may open with a number
        // ("c154 - 12 Days Later"). A dash set off by spaces, a number below the chapter's own, then words is a
        // title, not a range end -- read as one, the file held several chapters and was left out, and its volume
        // was never built.
        [TestCase("Sample Series c154 - 12 Days Later (2024) (Digital) (group).cbz", 154)]
        [TestCase("Sample Series c154 - 12-Day War (2024) (Digital) (group).cbz", 154)]
        [TestCase("Sample Series c112 - 100 Days Later (2024) (Digital) (group).cbz", 112)]
        [TestCase("Sample Series c012.5 - 3 Wishes (2024) (Digital) (group).cbz", 12.5)]
        [TestCase("Sample Series c012 - 1,000 Years (2024) (Digital) (group).cbz", 12)]
        [TestCase("Sample Series c112 - 100% Effort (2024) (Digital) (group).cbz", 112)]
        [TestCase("Sample Series c050 - 9:15 PM (2024) (Digital) (group).cbz", 50)]
        [TestCase("Sample.Series.c154.-.12.Days.Later.(2024).(Digital).(group).cbz", 154)]
        public void chapter_file_whose_title_opens_with_a_number_is_that_one_chapter(string fileName, double expected)
        {
            ChapterReleaseParser.ParseFile(fileName, "en").Should().Be(expected);
        }

        // A range stays a range: written tight whatever follows it, set off by spaces with only tags after it, or
        // with the chapter token repeated. A lone number after a spaced dash says too little to be a title.
        [TestCase("Series c001-006 Extras (Digital).cbz")]
        [TestCase("Series c001 - 006 (Digital).cbz")]
        [TestCase("Series c001 - c006 Extras (Digital).cbz")]
        [TestCase("Series c154 - 12 (2024) (Digital).cbz")]
        [TestCase("Series c154 - 12.cbz")]
        [TestCase("Series c154 - 12 2024 (Digital).cbz")]
        public void ranged_file_is_not_one_chapter_whatever_follows_it(string fileName)
        {
            ChapterReleaseParser.ParseFile(fileName, "en").Should().BeNull();
        }

        // Final review (2026-12-09): a range never runs backwards, so only a number BELOW the chapter's own is
        // surely no range end. One above it may be one ("c001 - 006 Extras" is six chapters, whatever word
        // follows), and the file stays a ranged one: left out, never stitched in as its first chapter.
        [TestCase("Series c001 - 006 Extras (Digital).cbz")]
        [TestCase("Series c010 - 011 The Duel (2024) (Digital) (group).cbz")]
        [TestCase("Series_c001_-_006_Omake.cbz")]
        [TestCase("Series c120 - 125 END.cbz")]
        [TestCase("Sample Series c012 - 100 Days Later (2024) (Digital) (group).cbz")]
        public void a_number_above_the_chapters_own_may_be_a_range_end_whatever_follows_it(string fileName)
        {
            ChapterReleaseParser.ParseFile(fileName, "en").Should().BeNull();
        }

        // ... and where a market puts its chapter word after the number ("第12 - 15話"), the number is the
        // token's own, in either order: never a title's.
        [TestCase("シリーズ 第12 - 15話 (Digital).cbz", "ja")]
        [TestCase("シリーズ 第15 - 12話 (Digital).cbz", "ja")]
        [TestCase("系列 第12 - 15话.cbz", "zh")]
        [TestCase("시리즈 12 - 15화.cbz", "ko")]
        public void a_spaced_range_of_another_market_stays_a_range(string fileName, string language)
        {
            ChapterReleaseParser.ParseFile(fileName, language).Should().BeNull();
        }

        // The batch bridge must not swallow a chapter release as a 1-9999 whole-series pack.
        [Test]
        public void chapter_release_searched_for_its_series_is_a_chapter_range_not_a_batch()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria("Weddingvenom c001-073 (Digital) (empyrealarrow)", new Author { Name = "Weddingvenom" }, new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Weddingvenom");
            result.ChapterRange.Should().NotBeNull();
            result.ChapterRange.Start.Should().Be(1);
            result.ChapterRange.End.Should().Be(73);
            result.VolumeStart.Should().BeNull();
            result.VolumeEnd.Should().BeNull();
            result.VolumeNumber.Should().BeNull();
            result.Quality.Quality.Should().Be(Quality.CbzChapters);
        }

        // Bare chapter ranges (2026-12-09): the groups that rip official chapters name a whole-series or
        // ranged chapter batch with a bare range ("Series 001-166 (2022-2024) (Digital) (group) [Completed]"),
        // while its files carry the token ("Series c131 ..."). The title reads as one of the series' names,
        // one range and only tags, and says so (Bare): a bare range may as well be volumes, which is the
        // caller's to rule out.
        [TestCase("Weddingvenom 001-073 (2021-2023) (Digital) (empyrealarrow)", "Weddingvenom", 1, 73)]
        [TestCase("Weddingvenom 074-081 (2024) (Digital) (empyrealarrow) [Completed]", "Weddingvenom", 74, 81)]
        [TestCase("【HOSHI NO UTA】 001-166 (2022-2024) (Digital) (Oak) [Completed]", "[Hoshi no Uta]", 1, 166)]
        public void bare_range_after_the_series_name_is_a_bare_chapter_range(string title, string series, double start, double end)
        {
            var range = ChapterReleaseParser.ParseTitle(title, series, NoAliases, "en");

            range.Should().NotBeNull();
            range.Start.Should().Be(start);
            range.End.Should().Be(end);
            range.Bare.Should().BeTrue();
            range.IsDigital.Should().BeTrue();
            range.IsScanlation.Should().BeFalse();
        }

        [Test]
        public void a_tokened_range_is_not_bare()
        {
            ChapterReleaseParser.ParseTitle("Weddingvenom c001-073 (Digital) (empyrealarrow)", "Weddingvenom", NoAliases, "en")
                .Bare.Should().BeFalse();
        }

        // Another word, another series, one number, years, a reversed range, or any volume token: not one. Nor
        // a range of one or two digits (final review): that is how a volume pack is named bare ("Series 01-20"),
        // while the chapter rippers pad to three ("001-130 as v01-13").
        [TestCase("Weddingvenom 001-073 Side Stories (Digital)", "Weddingvenom")]
        [TestCase("Weddingvenom Gaiden 001-073 (Digital)", "Weddingvenom")]
        [TestCase("Other Series 001-073 (Digital)", "Weddingvenom")]
        [TestCase("Weddingvenom 073 (Digital)", "Weddingvenom")]
        [TestCase("Weddingvenom 2021-2023 (Digital)", "Weddingvenom")]
        [TestCase("Weddingvenom 073-001 (Digital)", "Weddingvenom")]
        [TestCase("Weddingvenom 001-042 as v01-v05 (Digital-Compilation) (group)", "Weddingvenom")]
        [TestCase("Weddingvenom v01-08 + 072-081 (2021-2026) (Digital) (group)", "Weddingvenom")]
        [TestCase("Weddingvenom 001-073 (v01-v09) (Digital)", "Weddingvenom")]
        [TestCase("Weddingvenom 01-81 (2021-2026) (Digital) (group)", "Weddingvenom")]
        [TestCase("Weddingvenom 1-81 (2021-2026) (Digital) (group)", "Weddingvenom")]
        public void not_a_bare_chapter_range(string title, string series)
        {
            ChapterReleaseParser.ParseTitle(title, series, NoAliases, "en").Should().BeNull();
        }

        [Test]
        public void bare_range_batch_searched_for_its_series_is_a_bare_chapter_range()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "【HOSHI NO UTA】 001-166 (2022-2024) (Digital) (Oak) [Completed]",
                new Author { Name = "[Hoshi no Uta]" },
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("[Hoshi no Uta]");
            result.ChapterRange.Should().NotBeNull();
            result.ChapterRange.Start.Should().Be(1);
            result.ChapterRange.End.Should().Be(166);
            result.ChapterRange.Bare.Should().BeTrue();
            result.VolumeStart.Should().BeNull();
            result.VolumeNumber.Should().BeNull();
            result.Quality.Quality.Should().Be(Quality.CbzChapters);
        }

        // The series' own "Chapter 4" is no chapter range: the tokenless arc batch stays a batch.
        [Test]
        public void a_series_named_chapter_n_still_bridges_as_a_batch()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Re DAWN Starting Life in Another World Chapter 4 The Sanctuary and the Witch of Greed (Digital)",
                new Author { Name = "Re:DAWN -Starting Life in Another World- Chapter 4: The Sanctuary and the Witch of Greed" },
                new List<Book>());

            result.Should().NotBeNull();
            result.ChapterRange.Should().BeNull();
            result.VolumeStart.Should().Be(1);
        }

        [Test]
        public void chapter_release_of_another_series_is_not_attributed()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria("Kyoto Wraith re c010 (Digital)", new Author { Name = "Kyoto Wraith" }, new List<Book>());

            (result?.ChapterRange).Should().BeNull();
        }

        [Test]
        public void chapter_release_is_not_parsed_for_a_light_novel()
        {
            var author = new Author { Metadata = new AuthorMetadata { Name = "Overlord", ForeignAuthorId = "local-overlord~ln" } };

            var result = Parser.Parser.ParseBookTitleWithSearchCriteria("Overlord c010 (Digital)", author, new List<Book>());

            (result?.ChapterRange).Should().BeNull();
        }

        [Test]
        public void volume_tokened_release_keeps_no_chapter_range()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria("Weddingvenom v05 (Digital) (empyrealarrow)", new Author { Name = "Weddingvenom" }, new List<Book>());

            result.Should().NotBeNull();
            result.VolumeNumber.Should().Be(5);
            result.ChapterRange.Should().BeNull();
        }

        [Test]
        public void built_from_chapters_cbz_is_cbz_chapters_quality()
        {
            QualityParser.ParseQuality("Weddingvenom v01 (Built from chapters 1-9).cbz").Quality.Should().Be(Quality.CbzChapters);
        }

        // Fan translations (2026-11-05): the "(Fan translation" marker grades the lowest quality, in a release
        // title (no extension) or a file name, in any case.
        [TestCase("Sample Series v05 (Fan translation) (MangaDex)")]
        [TestCase("Sample Series v05 (fan translation, chapters 40\u201348).cbz")]
        [TestCase("Sample.Series.v05.(FAN TRANSLATION).cbz")]
        public void should_grade_a_fan_translation_by_its_marker(string name)
        {
            var result = QualityParser.ParseQuality(name);

            result.Quality.Should().Be(Quality.CbzFanTranslation);
            result.QualityDetectionSource.Should().Be(QualityDetectionSource.Name);
        }

        [TestCase("Sample Series v05 (Digital) (Group)")]
        [TestCase("Sample Series v05 Fan Translation Notes")]
        public void should_not_grade_other_names_as_fan_translation(string name)
        {
            QualityParser.ParseQuality(name).Quality.Should().NotBe(Quality.CbzFanTranslation);
        }

        [Test]
        public void a_plain_cbz_stays_cbz()
        {
            QualityParser.ParseQuality("Weddingvenom v01 (Digital) (empyrealarrow).cbz").Quality.Should().Be(Quality.CBZ);
        }

        // Loose chapters in a pack (2026-12-08): the release groups name a loose chapter with a bare number
        // right after the series' name ("Series 141 (2025) (Digital) (group).cbz"). The parser only reads the
        // number; whether it can be a chapter of the series is the caller's question.
        [TestCase("Sample Series 141 (2025) (Digital) (group).cbz", "Sample Series", 141)]
        [TestCase("Sample Series 082 (2025) (Digital) (group).cbz", "Sample Series", 82)]
        [TestCase("Sample Series - Night Reign 146 (2025) (Digital) (group).cbz", "Sample Series: Night Reign", 146)]
        [TestCase("Sample Series 073.5 (2025) (Digital).cbz", "Sample Series", 73.5)]
        [TestCase("[group] Sample Series 141 [Digital].cbz", "Sample Series", 141)]
        [TestCase("Sample_Series_141_(2025)_(Digital).cbz", "Sample Series", 141)]
        [TestCase("Sample.Series.141.(2025).(Digital).(group).cbz", "Sample Series", 141)]
        [TestCase("Golem No. 8 012 (2021) (Digital).cbz", "Golem No. 8", 12)]
        public void bare_numbered_file_parses_its_number(string fileName, string series, double expected)
        {
            ChapterReleaseParser.ParseBareFile(fileName, series, NoAliases).Should().Be(expected);
        }

        [Test]
        public void bare_numbered_file_is_read_under_an_alias_too()
        {
            ChapterReleaseParser.ParseBareFile("Sanpuru Shirizu 141 (2025) (Digital).cbz", "Sample Series", new[] { "Sanpuru Shirizu" }).Should().Be(141);
            ChapterReleaseParser.ParseBareFile("Sanpuru Shirizu - Sample Series 141 (2025) (Digital).cbz", "Sample Series", new[] { "Sanpuru Shirizu" }).Should().Be(141);
        }

        [TestCase("Sample Series v33 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series c141 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series Chapter 141 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series Special Edition (2026) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series 141 Extra (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series Extra 141 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Other Series 141 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series 141-150 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series 141 142 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Golem No. 8 (2021) (Digital).cbz", "Golem No. 8")]
        [TestCase("141 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series １４１ (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series 10th (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series 12345 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("Sample Series 141 v2 (2025) (Digital).cbz", "Sample Series")]
        [TestCase("", "Sample Series")]
        public void not_a_bare_numbered_file(string fileName, string series)
        {
            ChapterReleaseParser.ParseBareFile(fileName, series, NoAliases).Should().BeNull();
        }

        // A pack's title says which loose chapters ride along, right after its volume range.
        [TestCase("Sample Series v01-33 + 141-150 (2014-2025) (Digital) (group)", 141, 150)]
        [TestCase("Sanpuru Shirizu / Sample Series v01-14,082-095 (2019-2026) (Digital) (group)", 82, 95)]
        [TestCase("Sample Series v01-22,095-107 (2014-2021) (Digital) (group-repack+other)", 95, 107)]
        [TestCase("Sample.Series.v01-14.+.082-095.(2019-2026).(Digital).(group)", 82, 95)]
        [TestCase("Sample Series v01-v14 + 082 (2026) (Digital)", 82, 82)]
        [TestCase("Sample Series Vol. 1-14 + c082-c095 (Digital)", 82, 95)]
        [TestCase("Sample Series v01-14 & Ch. 82-95 (Digital)", 82, 95)]
        [TestCase("Sample Series v01-14 + 082-095.5 (Digital)", 82, 95.5)]
        public void pack_title_parses_the_loose_chapters_it_announces(string title, double start, double end)
        {
            var range = ChapterReleaseParser.ParsePackChapters(title);

            range.Should().NotBeNull();
            range.Start.Should().Be(start);
            range.End.Should().Be(end);
            range.IsDigital.Should().BeTrue();
            range.IsScanlation.Should().BeFalse();
        }

        [Test]
        public void pack_title_in_words_parses_the_loose_chapters_it_announces()
        {
            var range = ChapterReleaseParser.ParsePackChapters("Sample Series - Volumes 1 to 25 and Chapters 114 to 123");

            range.Start.Should().Be(114);
            range.End.Should().Be(123);
            range.IsDigital.Should().BeFalse();
        }

        [TestCase("Sample Series v01-33 (2014-2025) (Digital) (group)")]
        [TestCase("Sample Series v33 + 141-150 (2025) (Digital) (group)")]
        [TestCase("Sample Series 141-150 (2025) (Digital) (group)")]
        [TestCase("Sample Series v01-33 (2014-2025) + 141-150 (Digital)")]
        [TestCase("Sample Series v01-33 + 150-141 (Digital)")]
        [TestCase("Sample Series v01-33 + extras (Digital)")]
        [TestCase("Sample Series v01-33 + １４１ (Digital)")]
        [TestCase("Sample Series v01-33 + 141st Anniversary Book (Digital)")]
        [TestCase("")]
        [TestCase(null)]
        public void pack_title_without_announced_chapters(string title)
        {
            ChapterReleaseParser.ParsePackChapters(title).Should().BeNull();
        }

        [Test]
        public void pack_chapters_carry_the_titles_scan_and_digital_markers()
        {
            ChapterReleaseParser.ParsePackChapters("Sample Series v01-05 + 043-058 (Digital) (scans)").IsScanlation.Should().BeTrue();
            ChapterReleaseParser.ParsePackChapters("Sample Series c001-042 as v01-v05 + c043-058 (Digital-Compilation) (group)").IsDigital.Should().BeFalse();
        }

        [TestCase("Sample Series v01-33 + 141-150 (2014-2025) (Digital) (group)", true)]
        [TestCase("Sample Series (Digital) (group)", true)]
        [TestCase("Sample Series v01-33 (2014-2025) (group)", false)]
        [TestCase("Sample Series v01-33 (Digital) (group scans)", false)]
        [TestCase("Sample Series v01-13 (Digital-Compilation) (group)", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void official_means_digital_and_no_scan_marker(string title, bool expected)
        {
            ChapterReleaseParser.IsOfficial(title).Should().Be(expected);
        }

        // 2026-12-29: the word itself says fan translation. "Scan" alone does not: official volumes are scanned too.
        [TestCase("Sample Series (2014) [Various Scanlations] [CBZ]", true)]
        [TestCase("Sample Series v05 (Some Scanlators).cbz", true)]
        [TestCase("Sample Series v05 (2004) (c2c scan) [CBZ]", false)]
        [TestCase("Sample Series v05 (Scanlation).epub", false)]
        public void a_scanlation_grades_as_a_fan_translation(string name, bool fan)
        {
            (QualityParser.ParseQuality(name).Quality == Quality.CbzFanTranslation).Should().Be(fan);
        }
    }
}
