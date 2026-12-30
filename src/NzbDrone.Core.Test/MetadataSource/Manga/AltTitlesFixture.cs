using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.MetadataSource.Gcd;
using NzbDrone.Core.MetadataSource.Manga;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MetadataSource.Manga
{
    [TestFixture]
    public class AltTitlesFixture : CoreTest
    {
        [Test]
        public void should_keep_romaji_and_latin_synonyms_and_drop_non_latin()
        {
            var ani = new AniListSeries
            {
                RomajiTitle = "Kaijuu 8-gou",
                EnglishTitle = "Golem No. 8",
                Synonyms = new List<string>
                {
                    "Monster #8",
                    "怪獣8号",
                    "Кайдзю номер восемь"
                }
            };

            var titles = MangaSeriesMetadataProvider.BuildAltTitles("Golem No. 8", ani);

            titles.Should().Equal("Kaijuu 8-gou", "Monster #8");
        }

        [Test]
        public void should_drop_variants_of_the_display_name()
        {
            var ani = new AniListSeries
            {
                RomajiTitle = "Boku no Champion Institute",
                Synonyms = new List<string> { "MY CHAMPION INSTITUTE", "My  Champion-Institute" }
            };

            var titles = MangaSeriesMetadataProvider.BuildAltTitles("My Champion Institute", ani);

            titles.Should().Equal("Boku no Champion Institute");
        }

        // Review F3 (2026-09-24): TitleFold makes "Ranma 1/2" key like "Ranma ½", but the parser's
        // CleanAuthorName does not (ranma12 / ranma), so the spelled-out title stays a search and
        // parser key. An accent-only variant is a duplicate under both keys and is still dropped.
        [Test]
        public void a_title_the_parser_keys_differently_is_kept_even_when_the_fold_keys_it_alike()
        {
            var ranma = new AniListSeries { RomajiTitle = "Ranma \u00bd", EnglishTitle = "Ranma 1/2" };
            var yugi = new AniListSeries { RomajiTitle = "Fushigi Y\u016bgi", EnglishTitle = "Fushigi Yugi" };

            MangaSeriesMetadataProvider.BuildAltTitles("Ranma \u00bd", ranma).Should().Equal("Ranma 1/2");
            MangaSeriesMetadataProvider.BuildAltTitles("Fushigi Y\u00fbgi", yugi).Should().BeEmpty();
        }

        [Test]
        public void should_cap_at_four()
        {
            var ani = new AniListSeries
            {
                RomajiTitle = "Romaji Title",
                Synonyms = new List<string> { "Alt One", "Alt Two", "Alt Three", "Alt Four" }
            };

            var titles = MangaSeriesMetadataProvider.BuildAltTitles("Display Name", ani);

            titles.Should().HaveCount(4);
        }

        [Test]
        public void english_title_comes_first_when_it_differs_from_the_display_name()
        {
            var ani = new AniListSeries
            {
                RomajiTitle = "Re:Dawn kara Hajimeru Isekai Seikatsu",
                EnglishTitle = "Re:DAWN -Starting Life in Another World-"
            };

            var titles = MangaSeriesMetadataProvider.BuildAltTitles("Re:Dawn", ani);

            titles[0].Should().Be("Re:DAWN -Starting Life in Another World-");
            titles[1].Should().Be("Re:Dawn kara Hajimeru Isekai Seikatsu");
        }

        [Test]
        public void english_title_that_is_the_display_name_is_skipped()
        {
            var ani = new AniListSeries
            {
                RomajiTitle = "Blade Arc Online",
                EnglishTitle = "Blade Arc Online",
                Synonyms = new List<string> { "S.A.O" }
            };

            var titles = MangaSeriesMetadataProvider.BuildAltTitles("Blade Arc Online", ani);

            titles.Should().Equal("S.A.O");
        }

        [Test]
        public void should_return_empty_when_no_anilist_match()
        {
            MangaSeriesMetadataProvider.BuildAltTitles("Anything", null).Should().BeEmpty();
        }

        private static GcdAlias Row(string alias, string kind, string language = null)
        {
            return new GcdAlias { Alias = alias, Kind = kind, Language = language };
        }

        // Search spellings (2026-12-04, spec goal 1a): a spacing variant is another title to an indexer's word
        // search, so it is kept even though both older keys strip the space; a punctuation variant is not.
        [Test]
        public void word_variant_of_display_name_is_kept()
        {
            var ani = new AniListSeries { Synonyms = new List<string> { "Wedlock Toxin" } };

            MangaSeriesMetadataProvider.BuildAltTitles("Wedlocktoxin", ani).Should().Contain("Wedlock Toxin");
        }

        [Test]
        public void punctuation_variant_is_still_a_duplicate()
        {
            var ani = new AniListSeries { EnglishTitle = "Kaiju Unit No 8" };

            MangaSeriesMetadataProvider.BuildAltTitles("Kaiju Unit No. 8", ani).Should().BeEmpty();
        }

        // Search spellings (2026-12-04, spec goal 1b): an English line's own catalogue rows are alt titles too,
        // Latin-script titles of the title kinds only.
        [Test]
        public void catalogue_rows_fill_in_without_anilist()
        {
            var rows = new List<GcdAlias>
            {
                Row("Wedlock Toxin", "official"),
                Row("\u30a6\u30a7\u30c9\u30ed\u30c3\u30af", "official"),
                Row("Wedlocktoxin", "line"),
                Row("wedlock toxin", "search")
            };

            MangaSeriesMetadataProvider.BuildAltTitles("Wedlocktoxin", null, rows).Should().Equal("Wedlock Toxin");
        }

        [Test]
        public void catalogue_line_and_search_kinds_are_ignored()
        {
            var rows = new List<GcdAlias>
            {
                Row("Toxic Wedlock Line", "line"),
                Row("Wedlock Poison Key", "search")
            };

            MangaSeriesMetadataProvider.BuildAltTitles("Wedlocktoxin", null, rows).Should().BeEmpty();
        }

        [Test]
        public void bare_parenthetical_is_never_an_alias()
        {
            var rows = new List<GcdAlias>
            {
                Row("Short Story Collection", "official"),
                Row("Re:DAWN -Starting Over- Short Story Collection", "correction")
            };

            MangaSeriesMetadataProvider.BuildAltTitles("Re:Dawn (Short story collections)", null, rows)
                .Should().Equal("Re:DAWN -Starting Over- Short Story Collection");
        }

        [Test]
        public void anilist_first_then_catalogue_capped_at_four()
        {
            var ani = new AniListSeries
            {
                EnglishTitle = "Ani English Title",
                RomajiTitle = "Ani Romaji Title",
                Synonyms = new List<string> { "Ani Synonym Title" }
            };
            var rows = new List<GcdAlias>
            {
                Row("Row Official Title", "official"),
                Row("Row Romanized Title", "romanized"),
                Row("Row Alias Title", "alias")
            };

            MangaSeriesMetadataProvider.BuildAltTitles("Display Name", ani, rows)
                .Should().Equal("Ani English Title", "Ani Romaji Title", "Ani Synonym Title", "Row Official Title");
        }

        // Search spellings fix round 1 (2026-12-04): the display name without its parenthetical is the main line's
        // name; as an alias of the short-story entry it would claim every main-line "Re:Dawn v05".
        [Test]
        public void parenthetical_stripped_display_name_is_never_an_alias()
        {
            var ani = new AniListSeries { Synonyms = new List<string> { "Re:Dawn" } };
            var rows = new List<GcdAlias>
            {
                Row("Re:Dawn", "official"),
                Row("Re:Dawn Tanpenshuu", "romanized")
            };

            MangaSeriesMetadataProvider.BuildAltTitles("Re:Dawn (Short story collections)", ani).Should().BeEmpty();
            MangaSeriesMetadataProvider.BuildAltTitles("Re:Dawn (Short story collections)", null, rows).Should().Equal("Re:Dawn Tanpenshuu");
        }

        // Search spellings final fix (2026-12-04): a catalogue row of kind 'alias' on an English line carries sibling and
        // sequel line names, author names and redirect noise -- as a parser key it would take the sequel's packs.
        [Test]
        public void a_catalogue_alias_kind_row_is_not_an_alt_title()
        {
            var rows = new List<GcdAlias> { Row("Ashen Ghoul:re", "alias") };

            MangaSeriesMetadataProvider.BuildAltTitles("Ashen Ghoul", null, rows).Should().BeEmpty();
        }

        // Search spellings final fix (2026-12-04): a catalogue row whose words are all in the name is the parent line's
        // name (or a prefix of it), never this entry's other spelling.
        [Test]
        public void a_catalogue_row_adding_no_word_to_the_name_is_not_an_alt_title()
        {
            var rows = new List<GcdAlias> { Row("Blade Arc Online", "official") };

            MangaSeriesMetadataProvider.BuildAltTitles("Blade Arc Online: Girls' Ops", null, rows).Should().BeEmpty();
        }

        [Test]
        public void an_official_spacing_variant_and_a_correction_long_form_still_are_alt_titles()
        {
            var rows = new List<GcdAlias>
            {
                Row("Wedlock Toxin", "official"),
                Row("Wedlocktoxin: The Poisoned Vow", "correction")
            };

            MangaSeriesMetadataProvider.BuildAltTitles("Wedlocktoxin", null, rows)
                .Should().Equal("Wedlock Toxin", "Wedlocktoxin: The Poisoned Vow");
        }

        // Search spellings final fix 1d (2026-12-04): a non-English 'official' row names a foreign edition ("Bloomfall",
        // fr); as a parser key it would map any release of that name onto the English entry. It stays only as a
        // spacing/punctuation variant of the display name (the parser's key equal).
        [Test]
        public void a_non_english_official_row_is_not_an_alt_title()
        {
            var rows = new List<GcdAlias> { Row("Bloomfall", "official", "fr") };

            MangaSeriesMetadataProvider.BuildAltTitles("The Fragrant Garden", null, rows).Should().BeEmpty();
        }

        [Test]
        public void a_non_english_official_spacing_variant_still_is_an_alt_title()
        {
            var rows = new List<GcdAlias> { Row("Wedlock Toxin", "official", "de") };

            MangaSeriesMetadataProvider.BuildAltTitles("Wedlocktoxin", null, rows).Should().Equal("Wedlock Toxin");
        }

        [Test]
        public void an_english_official_row_that_adds_words_still_is_an_alt_title()
        {
            var rows = new List<GcdAlias> { Row("Fragrant Garden in Bloom", "official", "en") };

            MangaSeriesMetadataProvider.BuildAltTitles("The Fragrant Garden", null, rows).Should().Equal("Fragrant Garden in Bloom");
        }

        // Spin-off names (2026-12-29): "Series (Spin-Off)" is released as "Spin-Off v01"; that name is this entry's own.
        [Test]
        public void the_spin_off_named_in_parentheses_is_the_first_alias()
        {
            var ani = new AniListSeries { Synonyms = new List<string> { "Re:Dawn", "Tsukiakari no Haitatsunin" } };

            MangaSeriesMetadataProvider.BuildAltTitles("Re:Dawn (The Moonlit Courier)", ani)
                .Should().Equal("The Moonlit Courier", "Tsukiakari no Haitatsunin");
        }
    }
}
