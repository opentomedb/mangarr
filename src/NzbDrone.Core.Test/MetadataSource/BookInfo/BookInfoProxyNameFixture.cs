using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.MetadataSource.BookInfo;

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
    }
}
