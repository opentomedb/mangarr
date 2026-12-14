using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.MetadataSource.BookInfo;
using NzbDrone.Core.MetadataSource.Manga;

namespace NzbDrone.Core.Test.MetadataSource.BookInfo
{
    // A stored name is curated and never changes on refresh or rebind (2026-09-15): the
    // resolver's title names an entry only when it is being created.
    [TestFixture]
    public class BookInfoProxyNameFixture
    {
        private const string Fallback = "Redawn Starting Life In Another World Chapter 3 Truth Of Zero";
        private const string Proper = "Re:DAWN -Starting Life in Another World-, Chapter 3: Truth of Zero";

        [Test]
        public void an_existing_entry_keeps_its_stored_name_whatever_the_provider_resolves()
        {
            // a different AniList title (the Rokushin Tensa / Re:Dawn ch.4 rebind case)
            BookInfoProxy.ResolveDisplayName("Rokushin Tensa: Jobless Reincarnation", "Rokushin Tensa").Should().Be("Rokushin Tensa");
            BookInfoProxy.ResolveDisplayName(Proper, "Some Old Name").Should().Be("Some Old Name");

            // a mere case / punctuation variant of the stored name
            BookInfoProxy.ResolveDisplayName("RE: Dawn -Starting Life in Another World- Chapter 3: Truth of Zero", Proper).Should().Be(Proper);

            // the resolver echoed the de-slugged id (nothing matched)
            BookInfoProxy.ResolveDisplayName(Fallback, Proper).Should().Be(Proper);
        }

        [Test]
        public void a_new_entry_is_named_by_the_provider()
        {
            BookInfoProxy.ResolveDisplayName(Proper, null).Should().Be(Proper);
            BookInfoProxy.ResolveDisplayName(Proper, string.Empty).Should().Be(Proper);
            BookInfoProxy.ResolveDisplayName(Fallback, null).Should().Be(Fallback);
        }

        // Rokushin Tensa (2026-10-17): the provider's alternate titles leave out its own display name, so when
        // the stored name wins, AniList's English title "Rokushin Tensa: Jobless Reincarnation" was an alias
        // nowhere -- and every "Rokushin Tensa - Jobless Reincarnation" release was rejected as another series.
        [Test]
        public void the_providers_name_becomes_an_alias_when_the_stored_name_is_kept()
        {
            var aliases = new List<string> { "Rokushin Tensa: Isekai Ittara Honki Dasu" };

            BookInfoProxy.AliasesWithProviderName(aliases, "Rokushin Tensa: Jobless Reincarnation", "Rokushin Tensa")
                .Should().Equal("Rokushin Tensa: Jobless Reincarnation", "Rokushin Tensa: Isekai Ittara Honki Dasu");
        }

        [Test]
        public void the_providers_name_is_not_added_when_it_is_the_stored_name_or_already_an_alias()
        {
            var aliases = new List<string> { "Rokushin Tensa: Jobless Reincarnation" };

            BookInfoProxy.AliasesWithProviderName(aliases, "Rokushin Tensa", "Rokushin Tensa").Should().Equal("Rokushin Tensa: Jobless Reincarnation");
            BookInfoProxy.AliasesWithProviderName(aliases, "rokushin tensa - jobless reincarnation", "Rokushin Tensa").Should().Equal("Rokushin Tensa: Jobless Reincarnation");
        }

        // Search spellings (2026-12-04, spec goal 1a): the provider's name differing from the kept name only by a
        // space is the spelling releases carry ("Wedlock Toxin v01-11"), so it still leads.
        [Test]
        public void provider_name_word_variant_leads()
        {
            BookInfoProxy.AliasesWithProviderName(new List<string> { "X" }, "Wedlock Toxin", "Wedlocktoxin")
                .Should().Equal("Wedlock Toxin", "X");
        }

        // Search spellings (2026-12-04, spec goal 1c): the catalogue line's name is an alias whether or not AniList
        // matched this pass; an entry bound to neither still gets no provider name (it is the de-slugged echo).
        [Test]
        public void catalogue_line_name_is_an_alias_without_anilist_match()
        {
            var series = new MangaSeriesMetadata
            {
                DisplayName = "Re:Dawn (Short Story Collection)",
                AltTitles = new List<string>(),
                MatchedVia = null,
                TomeLineId = "rl_redawn_ss_en"
            };

            BookInfoProxy.SeriesAliases(series, "Re:Dawn (Short story collections)").Should().Contain("Re:Dawn (Short Story Collection)");

            series.TomeLineId = null;

            BookInfoProxy.SeriesAliases(series, "Re:Dawn (Short story collections)").Should().BeEmpty();
        }

        // Search spellings fix round 1 (2026-12-04): a line named like the kept name minus its parenthetical is the
        // main line's name, never an alias of the short-story entry.
        [Test]
        public void a_line_named_like_the_kept_names_base_is_not_an_alias()
        {
            var series = new MangaSeriesMetadata
            {
                DisplayName = "Re:Dawn",
                AltTitles = new List<string>(),
                TomeLineId = "rl_redawn_en"
            };

            BookInfoProxy.SeriesAliases(series, "Re:Dawn (Short story collections)").Should().BeEmpty();
        }

        // Search spellings fix round 1 (2026-12-04): only an English line's name is offered without an AniList match;
        // an edition line's display name may be native script or the edition's own title, as before.
        [Test]
        public void an_edition_lines_name_is_not_an_alias_without_anilist_match()
        {
            var series = new MangaSeriesMetadata
            {
                DisplayName = "La Toxine Nuptiale",
                AltTitles = new List<string>(),
                MatchedVia = null,
                TomeLineId = "rl_wedlock_fr",
                EditionLanguage = "fr"
            };

            BookInfoProxy.SeriesAliases(series, "Wedlocktoxin").Should().BeEmpty();
        }

        // Search spellings final fix (2026-12-04): a catalogue line name whose words are all in the kept name is the
        // parent line's ("Blade Arc Online" bound to "Blade Arc Online: Girls' Ops"), never an alias of this entry;
        // one that adds a word still is.
        [Test]
        public void a_catalogue_line_name_adding_no_word_to_the_kept_name_is_not_an_alias()
        {
            var series = new MangaSeriesMetadata
            {
                DisplayName = "Blade Arc Online",
                AltTitles = new List<string>(),
                MatchedVia = null,
                TomeLineId = "rl_bladearc_en"
            };

            BookInfoProxy.SeriesAliases(series, "Blade Arc Online: Girls' Ops").Should().BeEmpty();

            series.DisplayName = "Blade Arc Online: Girls' Ops Side";

            BookInfoProxy.SeriesAliases(series, "Blade Arc Online: Girls' Ops").Should().Equal("Blade Arc Online: Girls' Ops Side");
        }
    }
}
