using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Books;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.ParserTests
{
    // Manga search bridge: scene releases ("Series vN (Year) (Group)") have no author token and
    // can't fuzzy-match the edition title "Series Vol. N". When the release's own series matches
    // the searched author, ParseBookTitleWithSearchCriteria must attribute it and parse the volume.
    [TestFixture]
    public class ParseMangaSearchCriteriaFixture : CoreTest
    {
        private static Author Author(string name)
        {
            return new Author { Name = name };
        }

        private static Author AuthorWithAliases(string name, params string[] aliases)
        {
            return new Author { Metadata = new NzbDrone.Core.Books.AuthorMetadata { Name = name, Aliases = new List<string>(aliases) } };
        }

        private static Author LightNovel(string name)
        {
            return new Author { Metadata = new NzbDrone.Core.Books.AuthorMetadata { Name = name, ForeignAuthorId = "local-" + name.ToLowerInvariant().Replace(' ', '-') + "~ln" } };
        }

        // A tokenless batch of a LIGHT NOVEL grades by library: EPUB unless the title says
        // audiobook (Unknown Audio) or manga (CBZ, which the media-type spec refuses for a light
        // novel — D1). The manga default (CBZ) is untouched. Titles keep the bridge's shape
        // (series + trailing bracket groups only) -- anything else never bridges.
        [TestCase("Overlord [Yen On] [Stick]", "Overlord", "EPUB")]
        [TestCase("Overlord (Light Novel) [Stick]", "Overlord", "EPUB")]
        [TestCase("Overlord [Audiobook] [Troglodyte]", "Overlord", "Unknown Audio")]
        [TestCase("Overlord (Unabridged) [Troglodyte]", "Overlord", "Unknown Audio")]
        [TestCase("The Eminence in Twilight [Manga] [Digital]", "The Eminence in Twilight", "CBZ")]
        [TestCase("The Eminence in Twilight [Yen Press] [Stick]", "The Eminence in Twilight", "EPUB")]
        public void should_grade_tokenless_light_novel_batch_by_library(string title, string authorName, string expectedQuality)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, LightNovel(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.VolumeStart.Should().Be(1);
            result.Quality.Quality.Name.Should().Be(expectedQuality);
        }

        // 2026-09-21: a light-novel EPUB batch naming the series, an edition label and a bare range.
        [TestCase("[Synthworks] Scamp Does Not Sleep English Light Novels 1-15", "Scamp Does Not Sleep", 1, 15)]
        [TestCase("Scamp Does Not Sleep Light Novels 1-15 [EPUB]", "Scamp Does Not Sleep", 1, 15)]
        [TestCase("Overlord LN 1-16", "Overlord", 1, 16)]
        public void light_novel_epub_batch_with_a_bare_range_bridges_as_an_epub_pack(string title, string authorName, int start, int end)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, LightNovel(authorName), new List<Book>(), MediaType.Ebook);

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeStart.Should().Be(start);
            result.VolumeEnd.Should().Be(end);
            result.Quality.Quality.Should().Be(Quality.EPUB);
        }

        [Test]
        public void the_bare_range_bridge_never_fires_for_an_audio_search_or_a_manga_entry()
        {
            Parser.Parser.ParseBookTitleWithSearchCriteria("[Synthworks] Scamp Does Not Sleep English Light Novels 1-15", LightNovel("Scamp Does Not Sleep"), new List<Book>(), MediaType.Audio)
                .Should().BeNull();
            Parser.Parser.ParseBookTitleWithSearchCriteria("[Synthworks] Scamp Does Not Sleep English Light Novels 1-15", Author("Scamp Does Not Sleep"), new List<Book>())
                .Should().BeNull();
        }

        // The same audiobook-worded batch searched for a MANGA entry keeps the manga default.
        [Test]
        public void tokenless_manga_batch_with_audiobook_wording_still_grades_cbz()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria("Overlord (Unabridged) [Troglodyte]", Author("Overlord"), new List<Book>());

            result.Should().NotBeNull();
            result.Quality.Quality.Should().Be(Quality.CBZ);
        }

        [TestCase("Majutsu Kaiten v25 (2025) (Digital) (LuCaZ)", "Majutsu Kaiten", 25)]
        [TestCase("Majutsu.Kaiten.v20.(2023).(Digital).(LuCaZ).(comic)", "Majutsu Kaiten", 20)]
        [TestCase("Sawblade Man v13 (2023) (Digital) (1r0n)", "Sawblade Man", 13)]
        [TestCase("Fiend Hunter Vol. 23 (2021) (Digital)", "Fiend Hunter", 23)]
        [TestCase("Seven.Seas.Entertainment-Rokushin.Tensa.Jobless.Reincarnation.Vol.05.2017.Hybrid.Comic.eBook-BitBook", "Rokushin Tensa: Jobless Reincarnation", 5)]
        [TestCase("VIZ.Media-Majutsu.Kaiten.Vol.20.2023.Hybrid.Comic.eBook-BitBook", "Majutsu Kaiten", 20)]
        [TestCase("VIZ.Media.Majutsu.Kaiten.Vol.30.2026.HYBRiD.MANGA.eBook-PNLS", "Majutsu Kaiten", 30)]
        [TestCase("Seven.Seas.Entertainment.Rokushin.Tensa.Jobless.Reincarnation.Vol.05.2017.Hybrid.Comic.eBook-BitBook", "Rokushin Tensa: Jobless Reincarnation", 5)]
        [TestCase("Kodansha.Comics.Sawblade.Man.Vol.13.2023.HYBRiD.MANGA.eBook-BKS", "Sawblade Man", 13)]
        public void should_bridge_scene_volume_to_searched_author(string title, string authorName, int expectedVolume)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeNumber.Should().Be(expectedVolume);
        }

        // A whole-series pack ("Series Volumes 1 to 13") must bridge too: attributed to the
        // searched author with VolumeStart/VolumeEnd set, so GetBooks fans it out to every volume.
        [TestCase("Zanzazan Volumes 1 to 13 (2023) (Digital)", "Zanzazan", 1, 13)]
        [TestCase("Sawblade Man Vol. 1-11 [CBZ]", "Sawblade Man", 1, 11)]
        [TestCase("Rook x Household v01-v12 Complete", "Rook x Household", 1, 12)]
        public void should_bridge_whole_series_pack_to_searched_author(string title, string authorName, int start, int end)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeStart.Should().Be(start);
            result.VolumeEnd.Should().Be(end);
            result.VolumeNumber.Should().BeNull();
        }

        // The pack must survive the quality profile: a pack title carries no CBZ keyword, so the
        // quality parser must still default it to CBZ (Unknown would be rejected by the profile).
        [Test]
        public void should_default_whole_series_pack_to_cbz()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Zanzazan Volumes 1 to 13 (2023) (Digital)",
                Author("Zanzazan"),
                new List<Book>());

            result.Should().NotBeNull();
            result.Quality.Quality.Should().Be(Quality.CBZ);
        }

        [Test]
        public void should_bridge_when_searched_series_has_format_suffix_in_release()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Rokushin Tensa Jobless Reincarnation (Light Novel) v21 (2023)",
                Author("Rokushin Tensa Jobless Reincarnation"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Rokushin Tensa Jobless Reincarnation");
            result.VolumeNumber.Should().Be(21);
        }

        [Test]
        public void should_not_bridge_when_leading_words_are_not_a_known_publisher()
        {
            // Only a known publisher prefix may be shaved from the front of the parsed series:
            // "Shin Kyoto Wraith" would be a DIFFERENT series, not "Kyoto Wraith" published by "Shin".
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Shin.Kyoto.Wraith.Vol.03.2026.HYBRiD.MANGA.eBook-PNLS",
                Author("Kyoto Wraith"),
                new List<Book>());

            result.Should().BeNull();
        }

        [Test]
        public void should_not_bridge_when_series_does_not_match_searched_author()
        {
            // A release for a different series must not be attributed to the searched author, even
            // when the searched series has real monitored books to fuzzy-match against.
            var books = new List<Book>
            {
                new Book
                {
                    Title = "Sawblade Man Vol. 1",
                    Editions = new List<Edition> { new Edition { Title = "Sawblade Man Vol. 1", Monitored = true } }
                }
            };

            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "One Piece v105 (2024) (Digital)",
                Author("Sawblade Man"),
                books);

            result.Should().BeNull();
        }

        [Test]
        public void should_not_bridge_sequel_series_whose_name_extends_the_author()
        {
            // "Kyoto Wraith:re" is a DIFFERENT series from "Kyoto Wraith". The release's parsed series
            // ("Kyoto Wraith - re") is the searched author plus extra tokens, so it must be rejected —
            // the fuzzy fallback would otherwise prefix-match "Kyoto Wraith" inside it and grab the
            // wrong series. A monitored Vol. 1 is provided so a fuzzy fall-through could have matched.
            var books = new List<Book>
            {
                new Book
                {
                    Title = "Kyoto Wraith Vol. 1",
                    Editions = new List<Edition> { new Edition { Title = "Kyoto Wraith Vol. 1", Monitored = true } }
                }
            };

            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Kyoto Wraith - re v01 (2017) (Digital) (danke-Empire)",
                Author("Kyoto Wraith"),
                books);

            result.Should().BeNull();
        }

        // Token-first naming ("Vol 7 Zan za Zan", "Book 5 <series>") puts the series AFTER the
        // volume token, so the series must be read from the trailing text and matched exactly.
        [TestCase("Vol 7 Zan za Zan", "Zanzazan", 7)]
        [TestCase("Book 5 Zanzazan (2024) (Digital)", "Zanzazan", 5)]
        [TestCase("vol. 12 Sawblade Man", "Sawblade Man", 12)]
        public void should_bridge_token_first_naming(string title, string authorName, int expectedVolume)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeNumber.Should().Be(expectedVolume);
        }

        [Test]
        public void should_bridge_token_first_with_by_author_and_alias()
        {
            // "Book 5 Tensura by Fuse": series is the trailing "Tensura by Fuse" -> strip the credit
            // -> "Tensura", which resolves via the stored alias to the full series name.
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Book 5 Tensura by Fuse [ENG / CBZ]",
                AuthorWithAliases("That Time I Got Reborn as a Puddle", "TenSura", "Tensei Shitara Slime Datta Ken"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("That Time I Got Reborn as a Puddle");
            result.VolumeNumber.Should().Be(5);
        }

        [Test]
        public void should_bridge_abbreviation_alias_in_normal_order()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Tensura v10 (2024) (Digital)",
                AuthorWithAliases("That Time I Got Reborn as a Puddle", "TenSura"),
                new List<Book>());

            result.Should().NotBeNull();
            result.VolumeNumber.Should().Be(10);
        }

        [Test]
        public void should_not_bridge_token_first_when_series_is_unrelated()
        {
            // Token-first must not become a loophole: an unrelated series after the token is rejected.
            var books = new List<Book>
            {
                new Book
                {
                    Title = "Zanzazan Vol. 1",
                    Editions = new List<Edition> { new Edition { Title = "Zanzazan Vol. 1", Monitored = true } }
                }
            };

            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Vol 3 One Piece (2024) (Digital)",
                Author("Zanzazan"),
                books);

            result.Should().BeNull();
        }

        // Tokenless whole-series batches ("Series [Yen Press] [Stick]", no volume token anywhere)
        // are how a private tracker stocks most series. An exact normalized series match bridges them as a
        // whole-series pack (VolumeStart 1, open-ended end clamped by the library fan-out), so
        // pack decisioning can accept them when they fill missing volumes.
        [TestCase("That Time I Got Reborn as a Puddle (Digital)", "That Time I Got Reborn as a Puddle")]
        [TestCase("ReDAWN -Starting Life in Another World- The Frozen Bond (2022-2023) (Digital)", "Re:DAWN -Starting Life in Another World-, The Frozen Bond")]
        [TestCase("Rokushin Tensa - Jobless Reincarnation (Digital)", "Rokushin Tensa: Jobless Reincarnation")]
        public void should_bridge_tokenless_series_batch_as_whole_series_pack(string title, string authorName)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeStart.Should().Be(1);
            result.VolumeEnd.Should().BeGreaterOrEqualTo(999);
            result.Quality.Quality.Should().Be(Quality.CBZ);
        }

        [Test]
        public void should_not_bridge_tokenless_batch_for_unrelated_series()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "One Piece (Digital)",
                Author("Sawblade Man"),
                new List<Book>());

            result.Should().BeNull();
        }

        [Test]
        public void should_not_bridge_tokenless_batch_for_sequel_series()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Kyoto Wraith - re (Digital)",
                Author("Kyoto Wraith"),
                new List<Book>());

            result.Should().BeNull();
        }

        // The light-novel guard must survive the batch bridge: a batch of the right series carrying
        // only a square-bracketed ebook group tag ([Stick], [LuCaZ]) still bridges, but stays
        // Unknown quality so the manga profile rejects it — the real grabbed LN batches carried no
        // format token at all.
        [TestCase("That Time I Got Reborn as a Puddle [Yen Press] [Stick]", "That Time I Got Reborn as a Puddle")]
        [TestCase("Rokushin Tensa - Jobless Reincarnation [Seven Seas] [LuCaZ]", "Rokushin Tensa: Jobless Reincarnation")]
        public void tokenless_batch_with_ebook_signal_should_stay_unknown_quality(string title, string authorName)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.Quality.Quality.Should().Be(Quality.Unknown);
        }

        // An explicit EPUB token is not tokenless: the codec regex grades it EPUB before the bridge's
        // Unknown guard runs. The manga profile still rejects it (EPUB is not in its allowed list);
        // the Light Novel EPUB profile accepts it.
        [TestCase("That Time I Got Reborn as a Puddle [EPUB]", "That Time I Got Reborn as a Puddle")]
        public void explicit_epub_token_in_tokenless_batch_grades_epub(string title, string authorName)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.Quality.Quality.Should().Be(Quality.EPUB);
        }

        [Test]
        public void should_bridge_pack_with_leading_scene_tag()
        {
            // A leading "[Manga]" scene tag must not poison the series name — "[Manga] Kyoto Wraith
            // (v01-v05)" is a valid Kyoto Wraith pack and must attribute + fan out to volumes 1-5.
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "[Manga] Kyoto Wraith (v01-v05) (2015-2016) by Sui Ishida [ENG / CBZ] [VIP]",
                Author("Kyoto Wraith"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Kyoto Wraith");
            result.VolumeStart.Should().Be(1);
            result.VolumeEnd.Should().Be(5);
        }

        // A series literally named in brackets ("[Hoshi no Uta]") is stripped as if it were a scene
        // tag, which left no series to match: "[Hoshi No Uta] v13 (2026) (Digital) (ShelfLife)" was
        // rejected as unparseable while the volume sat on the tracker. The bracket contents are
        // tried as a series candidate too (CJK brackets normalized first).
        [TestCase("[Hoshi No Uta] v13 (2026) (Digital) (ShelfLife)", "[Hoshi no Uta]", 13)]
        [TestCase("【HOSHI NO UTA】 v13 (2026) (Digital) (ShelfLife)", "[Hoshi no Uta]", 13)]
        [TestCase("[Hoshi No Uta] v13 (2026) (Digital) (ShelfLife)", "Hoshi no Uta", 13)]
        public void should_bridge_series_named_in_brackets(string title, string authorName, int expectedVolume)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeNumber.Should().Be(expectedVolume);
        }

        // Usenet spells the same release with dots and square brackets throughout
        // ("[Hoshi.No.Uta].v13.[2026].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost"). A dotted name of two or three
        // words in brackets reads as a bracketed website prefix ("[site.co.uk]") and was removed with it, so no
        // series was left to match and the volume showed as "Unable to parse release". What the website rule
        // would remove stays when it is one of the searched series' own names.
        [TestCase("[Hoshi.No.Uta].v13.[2026].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost", "[Hoshi no Uta]", 13)]
        [TestCase("[Hoshi.No.Uta].v13.[2026].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost", "Hoshi no Uta", 13)]
        [TestCase("[Kyoto.Wraith].v07.[2021].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost", "Kyoto Wraith", 7)]
        [TestCase("Kyoto.Wraith - v07 (2021) (Digital) (ShelfLife)", "Kyoto Wraith", 7)]
        public void should_bridge_series_name_that_reads_as_a_website_prefix(string title, string authorName, int expectedVolume)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeNumber.Should().Be(expectedVolume);
            result.VolumeStart.Should().BeNull();
            result.Quality.Quality.Should().Be(Quality.CBZ);
        }

        [Test]
        public void should_bridge_alias_that_reads_as_a_website_prefix()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "[Hoshi.No.Uta].v13.[2026].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost",
                AuthorWithAliases("Song of the Stars", "[Hoshi no Uta]"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Song of the Stars");
            result.VolumeNumber.Should().Be(13);
        }

        [Test]
        public void should_bridge_tokenless_batch_whose_series_name_reads_as_a_website_prefix()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "[Hoshi.No.Uta].[2020-2026].[Digital].[ShelfLife]",
                Author("[Hoshi no Uta]"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("[Hoshi no Uta]");
            result.VolumeStart.Should().Be(1);
            result.VolumeEnd.Should().Be(9999);
        }

        // The website rule itself is untouched: a real site prefix still goes, bracketed or not, and a
        // website-shaped name of another series is still no match for the searched one.
        [TestCase("www.example.org - Kyoto Wraith v07 (2021) (Digital) (ShelfLife)")]
        [TestCase("[ www.example.org ] - Kyoto Wraith v07 (2021) (Digital) (ShelfLife)")]
        [TestCase("[example.co.uk] Kyoto Wraith v07 (2021) (Digital) (ShelfLife)")]
        public void should_still_drop_a_website_prefix(string title)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author("Kyoto Wraith"), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Kyoto Wraith");
            result.BookTitle.Should().Be("Kyoto Wraith");
            result.VolumeNumber.Should().Be(7);
        }

        [Test]
        public void should_not_bridge_website_shaped_name_of_unrelated_series()
        {
            Parser.Parser.ParseBookTitleWithSearchCriteria(
                    "[Hoshi.No.Uta].v13.[2026].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost",
                    Author("Kyoto Wraith"),
                    new List<Book>())
                .Should().BeNull();
        }

        // Final review (2026-12-09): the three cases above pass whether the website prefix goes or stays, since
        // the name before the volume is found either way. A tokenless batch is read whole, so there the prefix
        // decides: kept, the title reads "www example org - Kyoto Wraith" and is no batch of the series.
        [Test]
        public void should_still_drop_a_website_prefix_from_a_tokenless_batch()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "www.example.org - Kyoto Wraith (2020-2023) (Digital) (ShelfLife)",
                Author("Kyoto Wraith"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Kyoto Wraith");
            result.VolumeStart.Should().Be(1);
            result.VolumeEnd.Should().Be(9999);
        }

        // Final review (2026-12-09): a bracketed name is the series only when nothing else in the title names
        // one. Another work that leads with it ("[Hoshi No Uta] Encore v02") is not the searched series, in
        // either spelling, as a volume or as a tokenless batch -- it used to bridge as the series' own Vol. 2.
        [TestCase("[Hoshi.No.Uta].Encore.v02.[2026].[Digital].[ShelfLife].cbz-[N-Z-B]-xpost")]
        [TestCase("[Hoshi No Uta] Encore v02 (2026) (Digital) (ShelfLife)")]
        [TestCase("[Hoshi.No.Uta].Encore.[2020-2026].[Digital].[ShelfLife]")]
        [TestCase("[Hoshi No Uta] Encore (2020-2026) (Digital) (ShelfLife)")]
        public void should_not_bridge_another_work_that_leads_with_the_bracketed_series_name(string title)
        {
            Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author("[Hoshi no Uta]"), new List<Book>())
                .Should().BeNull();
        }

        // A leading scene tag must still not be mistaken for the series of an unrelated release.
        [Test]
        public void should_not_bridge_bracket_tag_of_unrelated_series()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "[danke-Empire] One Piece v105 (2024) (Digital)",
                Author("Sawblade Man"),
                new List<Book>());

            result.Should().BeNull();
        }

        // Nyaa dual-title headers ("Romaji / English", "Romaji | English") name the series twice;
        // either half must match the searched series, for single volumes and packs alike.
        [TestCase("Tensei Shitara Slime Datta Ken / That Time I Got Reborn as a Puddle v26 (2025) (Digital)", "That Time I Got Reborn as a Puddle", 26)]
        [TestCase("Kekkon suru tte, Hontou desu ka | 365 Days to the Harvest v11 (2026) (Digital) (1r0n)", "365 Days to the Harvest", 11)]
        [TestCase("That Time I Got Reborn as a Puddle / Tensei Shitara Slime Datta Ken v26 (2025) (Digital)", "That Time I Got Reborn as a Puddle", 26)]
        public void should_bridge_dual_title_single_volume(string title, string authorName, int expectedVolume)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeNumber.Should().Be(expectedVolume);
        }

        [TestCase("Tensei Shitara Slime Datta Ken / That Time I Got Reborn as a Puddle v01-28,125-137 (2017-2025) (Digital)", "That Time I Got Reborn as a Puddle", 1, 28)]
        [TestCase("Kekkon suru tte, Hontou desu ka | 365 Days to the Harvest v01-10 (2023-2026) (Digital) (1r0n)", "365 Days to the Harvest", 1, 10)]
        public void should_bridge_dual_title_pack(string title, string authorName, int start, int end)
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, Author(authorName), new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be(authorName);
            result.VolumeStart.Should().Be(start);
            result.VolumeEnd.Should().Be(end);
        }

        [Test]
        public void should_bridge_dual_title_tokenless_batch()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Tensei Shitara Slime Datta Ken / That Time I Got Reborn as a Puddle (Digital) (nao + danke-Empire + Slikk)",
                Author("That Time I Got Reborn as a Puddle"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("That Time I Got Reborn as a Puddle");
            result.VolumeStart.Should().Be(1);
            result.VolumeEnd.Should().BeGreaterOrEqualTo(999);
        }

        // Bare chapter ranges, final review (2026-12-09): a two-digit bare range after a dual title is how a
        // volume pack is named, so it is still the whole-series batch it was; the chapter reading takes three
        // digits and does not come before the batch bridge here.
        [Test]
        public void should_still_bridge_a_dual_title_batch_with_a_two_digit_bare_range()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Hoshi no Uta / Song of the Stars 01-28 (Digital) (group)",
                AuthorWithAliases("Song of the Stars", "Hoshi no Uta"),
                new List<Book>());

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Song of the Stars");
            result.ChapterRange.Should().BeNull();
            result.VolumeStart.Should().Be(1);
            result.VolumeEnd.Should().BeGreaterOrEqualTo(999);
        }

        // A dual title still cannot smuggle in a different series: neither half matches.
        [Test]
        public void should_not_bridge_dual_title_of_unrelated_series()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Tensura Nikki / The Slime Diaries v01 (2020) (Digital)",
                Author("That Time I Got Reborn as a Puddle"),
                new List<Book>());

            result.Should().BeNull();
        }

        // Light-novel ebook bridge (2026-09-20, T2): usenet names an ebook after its WRITER
        // ("Reki.Kawahara.-.Blade.Arc.Online-.Unital.Ring.I.21.(epub)"), so the series attribution
        // above refuses it and no volume token exists to bridge. EbookReleaseMatcher names the one
        // searched volume the release IS; it runs for a light novel on an EPUB or untyped search
        // only -- an audio search is the audiobook bridge's, and a manga entry never enters.
        private static Author LightNovelWriter(string name, string writer)
        {
            return new Author
            {
                Metadata = new NzbDrone.Core.Books.AuthorMetadata
                {
                    Name = name,
                    Writer = writer,
                    ForeignAuthorId = "local-" + name.ToLowerInvariant().Replace(' ', '-') + "~ln"
                }
            };
        }

        private static List<Book> SaoVolumes()
        {
            return new List<Book>
            {
                SaoVolume(21, "Unital Ring I"),
                SaoVolume(22, "Kiss and Fly")
            };
        }

        private static Book SaoVolume(double number, string subtitle)
        {
            var book = new Book
            {
                Id = (int)number,
                Title = $"Blade Arc Online Vol. {number}",
                VolumeNumber = number,
                Subtitle = subtitle
            };

            book.Editions = new List<Edition>
            {
                new Edition { BookId = book.Id, MediaType = MediaType.Ebook, Title = book.Title, Monitored = true }
            };

            return book;
        }

        [Test]
        public void should_bridge_a_writer_prefixed_ebook_release_on_an_ebook_search()
        {
            const string title = "Reki.Kawahara.-.Blade.Arc.Online-.Unital.Ring.I.21.(epub)";

            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(title, LightNovelWriter("Blade Arc Online", "Reki Kawahara"), SaoVolumes(), MediaType.Ebook);

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Blade Arc Online");
            result.BookTitle.Should().Be("Blade Arc Online Vol. 21");
            result.VolumeNumber.Should().Be(21);
            result.ReleaseTitle.Should().Be(title);
            result.Quality.Quality.Should().Be(Quality.EPUB);
        }

        [Test]
        public void should_bridge_a_writer_prefixed_ebook_release_on_an_untyped_search()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "TurtleMe - [The Dawn After the Dusk 02] - New Heights (epub)",
                LightNovelWriter("The Dawn After the Dusk", "Turtleme"),
                new List<Book> { Tbate2() });

            result.Should().NotBeNull();
            result.VolumeNumber.Should().Be(2);
        }

        private static Book Tbate2()
        {
            var book = new Book
            {
                Id = 2,
                Title = "The Dawn After the Dusk Vol. 2",
                VolumeNumber = 2,
                Subtitle = "The Dawn After The Dusk, No. 2"
            };

            book.Editions = new List<Edition>
            {
                new Edition { BookId = book.Id, MediaType = MediaType.Ebook, Title = book.Title, Monitored = true },
                new Edition { BookId = book.Id, MediaType = MediaType.Audio, Title = book.Title, AudiobookTitle = "New Heights", Monitored = true }
            };

            return book;
        }

        [Test]
        public void should_not_bridge_a_writer_prefixed_ebook_release_on_an_audio_search()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Reki.Kawahara.-.Blade.Arc.Online-.Unital.Ring.I.21.(epub)",
                LightNovelWriter("Blade Arc Online", "Reki Kawahara"),
                SaoVolumes(),
                MediaType.Audio);

            (result?.VolumeNumber).Should().BeNull();
        }

        [Test]
        public void should_not_bridge_a_writer_prefixed_ebook_release_for_a_manga_entry()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "Reki.Kawahara.-.Blade.Arc.Online-.Unital.Ring.I.21.(epub)",
                Author("Blade Arc Online"),
                SaoVolumes(),
                MediaType.Ebook);

            (result?.VolumeNumber).Should().BeNull();
        }

        // Audit regression (2026-09-20): a scanlation-tagged volume whose subtitle ends in a roman
        // numeral must still read as volume 21 -- the leading "[WtF-aNiMe]" tag is not the series
        // and the trailing "I" is part of the subtitle, never a volume.
        [Test]
        public void should_bridge_a_bracket_tagged_volume_with_a_roman_numeral_subtitle()
        {
            var result = Parser.Parser.ParseBookTitleWithSearchCriteria(
                "[WtF-aNiMe]Blade.Arc.Online.v21.-.Unital.Ring.I.[Yen.Press].[LuCaZ].epub-xpost",
                LightNovelWriter("Blade Arc Online", "Reki Kawahara"),
                SaoVolumes(),
                MediaType.Ebook);

            result.Should().NotBeNull();
            result.AuthorName.Should().Be("Blade Arc Online");
            result.VolumeNumber.Should().Be(21);
        }
    }
}
