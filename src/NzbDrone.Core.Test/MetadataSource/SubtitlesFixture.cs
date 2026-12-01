using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MetadataSource
{
    // Audiobook identity B1 (2026-09-17, D3): the one subtitle rule, driven by the SAO / Re:DAWN /
    // Overlord / K-ON! shapes Audible and Google actually return. Aliases stay out of the [TestCase]
    // table (NUnit unwraps an array argument); the Re:DAWN alias row is its own test.
    [TestFixture]
    public class SubtitlesFixture : CoreTest
    {
        [TestCase("Blade Arc Online 2: Aincrad (light novel)", null, null, "Blade Arc Online", 2, "Aincrad")]
        [TestCase("Blade Arc Online 7 (light novel)", "Mother's Rosary", null, "Blade Arc Online", 7, "Mother's Rosary")]
        [TestCase("Blade Arc Online 21 (light novel)", null, "Unital Ring I", "Blade Arc Online", 21, "Unital Ring I")]
        [TestCase("Blade Arc Online 1: Aincrad", null, null, "Blade Arc Online", 1, "Aincrad")]
        [TestCase("Blade Arc Online 3: Fairy Dance (light novel)", null, null, "Blade Arc Online", 2, null)]
        [TestCase("Lone Ascension, Vol. 3", null, null, "Lone Ascension", 3, null)]
        [TestCase("K-ON!, Vol. 1: Vol. 1", null, null, "K-ON!", 1, null)]
        [TestCase("Overlord 5: The Paladin of the Holy Kingdom", null, null, "Overlord", 5, "The Paladin of the Holy Kingdom")]
        [TestCase("Blade Arc Online 2 (light novel)", "Aincrad (light novel)", null, "Blade Arc Online", 2, "Aincrad")]
        [TestCase("Blade Arc Online 2 (light novel)", "Blade Arc Online", null, "Blade Arc Online", 2, null)]
        [TestCase("Blade Arc Online 2 (light novel)", "Vol. 2", null, "Blade Arc Online", 2, null)]
        [TestCase("Blade Arc Online 2 (light novel)", "II", null, "Blade Arc Online", 2, null)]
        [TestCase("Blade Arc Online Progressive 2: Foo", null, null, "Blade Arc Online", 2, null)]
        [TestCase("Overlord 1 (light novel)", "Overlord, Book 1", null, "Overlord", 1, null)]
        [TestCase("Blade Arc Online 2 (light novel)", "Blade Arc Online 2", null, "Blade Arc Online", 2, null)]
        [TestCase("Blade Arc Online 2 (light novel)", "A Light Novel", null, "Blade Arc Online", 2, null)]
        [TestCase("Blade Arc Online 3 (light novel)", "vol. 3", null, "Blade Arc Online", 3, null)]
        public void derive(string title, string subtitle, string seriesBookTitle, string seriesName, double volumeNumber, string expected)
        {
            Subtitles.Derive(title, subtitle, seriesBookTitle, seriesName, null, volumeNumber).Should().Be(expected);
        }

        [Test]
        public void a_volume_without_a_subtitle_is_null_even_when_the_series_is_an_alias()
        {
            Subtitles.Derive("Re:DAWN -Starting Life in Another World-, Vol. 1 (light novel)", null, null, "Re:Dawn", new[] { "Re:DAWN -Starting Life in Another World-" }, 1)
                .Should().BeNull();
        }

        [Test]
        public void an_alias_series_prefix_is_accepted()
        {
            Subtitles.Derive("Re:DAWN -Starting Life in Another World- 3: Truth of Zero", null, null, "Re:Dawn", new[] { "Re:DAWN -Starting Life in Another World-" }, 3)
                .Should().Be("Truth of Zero");
        }

        // Fix wave (2026-09-17, I1): the gate rejects the series named by an alias too, not only by
        // its display name.
        [Test]
        public void a_candidate_that_is_an_alias_of_the_series_is_null()
        {
            Subtitles.Derive("Re:DAWN -Starting Life in Another World-, Vol. 1 (light novel)", "Re:DAWN -Starting Life in Another World-", null, "Re:Dawn", new[] { "Re:DAWN -Starting Life in Another World-" }, 1)
                .Should().BeNull();
        }

        [Test]
        public void all_null_is_null()
        {
            Subtitles.Derive(null, null, null, "Blade Arc Online", null, 1).Should().BeNull();
        }

        // Aincrad subtitle (2026-09-23, controller ruling): the catalogue artifact's own volume
        // title is trusted even when it equals one of the entry's own aliases (SAO's "Aincrad").
        [Test]
        public void a_trusted_artifact_candidate_that_is_an_alias_of_the_series_is_not_rejected()
        {
            Subtitles.Derive(null, "Aincrad", null, "Blade Arc Online", new[] { "Aincrad" }, 1, trustedArtifactCandidate: true)
                .Should().Be("Aincrad");
        }

        // The default (Audible/Google candidates) keeps the gate -- only an explicitly trusted
        // artifact candidate bypasses it.
        [Test]
        public void an_untrusted_candidate_that_is_an_alias_of_the_series_is_still_null()
        {
            Subtitles.Derive(null, "Aincrad", null, "Blade Arc Online", new[] { "Aincrad" }, 1)
                .Should().BeNull();
        }

        // Junk subtitle filter (fix round 3, 2026-09-24): live finding after 10.0.0.557 --
        // Audible/Google put the whole volume label into their subtitle field instead of a real arc
        // name for 10 Rokushin Tensa/Academy of the Chosen volumes, and it reached calibre/ABS as
        // "Rokushin Tensa: Jobless Reincarnation: Jobless Reincarnation (Light Novel), Vol. 1 (Vol. 1)".
        [TestCase(null, "Jobless Reincarnation (Light Novel), Vol. 1", null, "Rokushin Tensa: Jobless Reincarnation", 1)]
        [TestCase(null, "Light Novel, Vol. 5", null, "Academy of the Chosen", 5)]
        [TestCase(null, "Light Novel (Academy of the Chosen, Book 26)", null, "Academy of the Chosen", 10)]
        public void derive_rejects_the_junk_subtitles_from_the_live_finding(string title, string subtitle, string seriesBookTitle, string seriesName, double volumeNumber)
        {
            Subtitles.Derive(title, subtitle, seriesBookTitle, seriesName, null, volumeNumber).Should().BeNull();
        }

        // A genuine arc/volume subtitle keeps working -- the filter must not overreach.
        [TestCase("Aincrad", "Blade Arc Online")]
        [TestCase("Alicization Uniting", "Blade Arc Online")]
        [TestCase("Boy Meets Girl, Compulsively", "Rokushin Tensa: Jobless Reincarnation")]
        public void a_genuine_arc_subtitle_is_still_accepted(string subtitle, string seriesName)
        {
            Subtitles.Derive(null, subtitle, null, seriesName, null, 1).Should().Be(subtitle);
        }

        [TestCase("Vol. 1")]
        [TestCase("Vol 1")]
        [TestCase("Volume 12")]
        [TestCase("Book 26")]
        [TestCase("#3")]
        [TestCase("v1")]
        [TestCase("v 1")]
        public void is_junk_rejects_a_re_stated_volume_number_anywhere_in_the_text(string token)
        {
            Subtitles.IsJunk($"Some Arc Name, {token}", "Some Series").Should().BeTrue();
        }

        // Manga volume titles (2026-11-06): Google names some volumes "Volume One" / "volume nine" --
        // a volume label with its number spelled out. Only as the whole candidate: a number word
        // inside a real title ("Book One of the Saga") says nothing against it.
        [TestCase("Volume One")]
        [TestCase("volume nine")]
        [TestCase("Book Two")]
        [TestCase("Vol. Twelve")]
        [TestCase(" Volume Twenty ")]
        public void is_junk_rejects_a_spelled_out_volume_label(string candidate)
        {
            Subtitles.IsJunk(candidate, "Some Series").Should().BeTrue();
            Subtitles.Derive(null, candidate, null, "Some Series", null, 1).Should().BeNull();
        }

        [TestCase("Book One of the Saga")]
        [TestCase("Volume of Sorrows")]
        [TestCase("One More Dawn")]
        public void a_number_word_inside_a_title_is_no_volume_label(string candidate)
        {
            Subtitles.IsJunk(candidate, "Some Series").Should().BeFalse();
        }

        [TestCase("(Light Novel)")]
        [TestCase("light novel")]
        [TestCase("LIGHT NOVEL")]
        [TestCase("LightNovel")]
        public void is_junk_rejects_the_light_novel_tag_anywhere_in_the_text(string token)
        {
            Subtitles.IsJunk($"Some Arc Name {token}", "Some Series").Should().BeTrue();
        }

        [Test]
        public void is_junk_rejects_a_candidate_containing_the_whole_series_name()
        {
            Subtitles.IsJunk("A prefix, Academy of the Chosen, a suffix", "Academy of the Chosen").Should().BeTrue();
        }

        [Test]
        public void is_junk_rejects_a_candidate_containing_the_series_names_main_segment_after_a_colon()
        {
            Subtitles.IsJunk("Jobless Reincarnation", "Rokushin Tensa: Jobless Reincarnation").Should().BeTrue();
        }

        [Test]
        public void is_junk_does_not_reject_a_genuine_arc_name()
        {
            Subtitles.IsJunk("Aincrad", "Blade Arc Online").Should().BeFalse();
            Subtitles.IsJunk("Alicization Uniting", "Blade Arc Online").Should().BeFalse();
        }

        // Full-title subtitles (2026-09-24, the maintainer: "Scamp Does Not Sleep have subtitles that should be
        // present in Mangarr for LN's too"): Yen Press's own volume titles for the line, as the
        // OpenTome artifact carries them. Vol 16's "+" is part of the published title (Yen Press,
        // Amazon, Audible: "Scamp Does Not Sleep of a Beach Queen + (light novel)"); only the
        // trailing "(light novel)" edition tag goes.
        [TestCase("Scamp Does Not Sleep of Bunny Girl Senpai", 1, "Scamp Does Not Sleep of Bunny Girl Senpai")]
        [TestCase("Scamp Does Not Sleep of Petite Devil Kohai", 2, "Scamp Does Not Sleep of Petite Devil Kohai")]
        [TestCase("Scamp Does Not Sleep of Logical Witch", 3, "Scamp Does Not Sleep of Logical Witch")]
        [TestCase("Scamp Does Not Sleep of Siscon Idol", 4, "Scamp Does Not Sleep of Siscon Idol")]
        [TestCase("Scamp Does Not Sleep of a Sister Home Alone", 5, "Scamp Does Not Sleep of a Sister Home Alone")]
        [TestCase("Scamp Does Not Sleep of a Dreaming Girl", 6, "Scamp Does Not Sleep of a Dreaming Girl")]
        [TestCase("Scamp Does Not Sleep of His First Love", 7, "Scamp Does Not Sleep of His First Love")]
        [TestCase("Scamp Does Not Sleep of a Sister Venturing Out", 8, "Scamp Does Not Sleep of a Sister Venturing Out")]
        [TestCase("Scamp Does Not Sleep of a Knapsack Kid", 9, "Scamp Does Not Sleep of a Knapsack Kid")]
        [TestCase("Scamp Does Not Sleep of a Lost Singer", 10, "Scamp Does Not Sleep of a Lost Singer")]
        [TestCase("Scamp Does Not Sleep of a Nightingale", 11, "Scamp Does Not Sleep of a Nightingale")]
        [TestCase("Scamp Does Not Sleep of His Student", 12, "Scamp Does Not Sleep of His Student")]
        [TestCase("Scamp Does Not Sleep of Santa Claus", 13, "Scamp Does Not Sleep of Santa Claus")]
        [TestCase("Scamp Does Not Sleep of His Girlfriend", 14, "Scamp Does Not Sleep of His Girlfriend")]
        [TestCase("Scamp Does Not Sleep of a Dear Friend", 15, "Scamp Does Not Sleep of a Dear Friend")]
        [TestCase("Scamp Does Not Sleep of a Beach Queen + (light novel)", 16, "Scamp Does Not Sleep of a Beach Queen +")]
        [TestCase("Scamp Does Not Sleep of a Beach Queen +", 16, "Scamp Does Not Sleep of a Beach Queen +")]
        public void a_full_volume_title_opening_with_the_series_name_is_the_subtitle(string candidate, double volumeNumber, string expected)
        {
            Subtitles.Derive(null, candidate, null, "Scamp Does Not Sleep", null, volumeNumber, trustedArtifactCandidate: true).Should().Be(expected);

            // Review fix (2026-09-24): only the catalogue's own title gets the exception.
            Subtitles.Derive(null, candidate, null, "Scamp Does Not Sleep", null, volumeNumber).Should().BeNull();
        }

        // Other lines in the artifact whose volume titles open with the line name.
        [TestCase("Fullmetal Alchemist: The Land of Sand", "Fullmetal Alchemist")]
        [TestCase("Kokoro Connect Hito Random", "Kokoro Connect")]
        [TestCase("Book Girl and the Suicidal Mime", "Book Girl")]
        [TestCase("Blade Arc Online Alternative Gun Gale Online I: Squad Jam", "Blade Arc Online Alternative Gun Gale Online")]
        [TestCase("Magical Girl Raising Project: Restart (Part 1)", "Magical Girl Raising Project")]
        public void is_full_title_accepts_a_real_volume_title_that_opens_with_the_series_name(string candidate, string seriesName)
        {
            Subtitles.IsFullTitle(candidate, seriesName).Should().BeTrue();
            Subtitles.IsJunk(candidate, seriesName).Should().BeFalse();
        }

        // Still junk: the series restated (alone, with a number, with edition words, with one word
        // more), the name not as a whole-word prefix, the Vol./Light Novel tokens, and the
        // "contains a series segment elsewhere" shapes from the Mushoku finding.
        [TestCase("Scamp Does Not Sleep", "Scamp Does Not Sleep")]
        [TestCase("Scamp Does Not Sleep 2", "Scamp Does Not Sleep")]
        [TestCase("Scamp Does Not Sleep of", "Scamp Does Not Sleep")]
        [TestCase("Scamp Does Not Sleep +", "Scamp Does Not Sleep")]
        [TestCase("Scamp Does Not Sleep Novel Series", "Scamp Does Not Sleep")]
        [TestCase("Scamp Does Not Sleep (Light Novel) of Petite Devil Kohai", "Scamp Does Not Sleep")]
        [TestCase("Scamp Does Not Sleep of Petite Devil Kohai, Vol. 2", "Scamp Does Not Sleep")]
        [TestCase("Scamp Does Not Sleeper of Bunny Girls", "Scamp Does Not Sleep")]
        [TestCase("Petite Devil Kohai: Scamp Does Not Sleep", "Scamp Does Not Sleep")]
        [TestCase("Blade Arc Online Progressive", "Blade Arc Online")]
        [TestCase("Blade Arc Online Progressive 2", "Blade Arc Online")]
        [TestCase("Blade Arc Online Progressive 1", "Blade Arc Online Progressive")]
        [TestCase("Rokushin Tensa: Jobless Reincarnation (Light Novel), Vol. 1", "Rokushin Tensa: Jobless Reincarnation")]
        [TestCase("Jobless Reincarnation (Light Novel), Vol. 1", "Rokushin Tensa: Jobless Reincarnation")]
        [TestCase("Jobless Reincarnation", "Rokushin Tensa: Jobless Reincarnation")]
        [TestCase("Rokushin Tensa: Jobless Reincarnation Recollections", "Rokushin Tensa: Jobless Reincarnation")]
        public void is_junk_still_rejects_the_series_restated(string candidate, string seriesName)
        {
            Subtitles.IsJunk(candidate, seriesName).Should().BeTrue();
        }

        // Arc/volume subtitles that never named the series are unchanged.
        [TestCase("Truth of Zero", "Re:Dawn")]
        [TestCase("Aincrad", "Blade Arc Online")]
        [TestCase("Unital Ring I", "Blade Arc Online")]
        [TestCase("Aria of a Starless Night", "Blade Arc Online Progressive")]
        [TestCase("Barcarolle of Froth", "Blade Arc Online Progressive")]
        [TestCase("Oh! My Useless Goddess!", "SoraKiba: God's Blessing on this Wonderful World!")]
        [TestCase("God's Blessing on These Wonderful Adventurers!", "SoraKiba: God's Blessing on this Wonderful World!")]
        [TestCase("Megumin's Turn", "SoraKiba: An Explosion on this Wonderful World!")]
        [TestCase("Boy Meets Girl, Compulsively", "Rokushin Tensa: Jobless Reincarnation")]
        public void an_arc_subtitle_is_unchanged_by_the_full_title_rule(string candidate, string seriesName)
        {
            Subtitles.IsFullTitle(candidate, seriesName).Should().BeFalse();
            Subtitles.IsJunk(candidate, seriesName).Should().BeFalse();
            Subtitles.Derive(null, candidate, null, seriesName, null, 1).Should().Be(candidate);
        }

        // "<series>: X" subtitles (2026-09-24, controller): the exact series name + ": " opening the
        // candidate is cut and the remainder is the subtitle -- one-word titles included (Kyoto Wraith,
        // Magical Girl Raising Project, from the OpenTome artifact). The remainder still faces every
        // gate; a name that is not at the start stays rejected (Haruhi, Slayers).
        [TestCase("Kyoto Wraith: Days", "Kyoto Wraith", "Days")]
        [TestCase("Kyoto Wraith: Void", "Kyoto Wraith", "Void")]
        [TestCase("Kyoto Wraith: Past", "Kyoto Wraith", "Past")]
        [TestCase("Magical Girl Raising Project: Black", "Magical Girl Raising Project", "Black")]
        [TestCase("Magical Girl Raising Project: Red", "Magical Girl Raising Project", "Red")]
        [TestCase("Magical Girl Raising Project: QUEENS", "Magical Girl Raising Project", "QUEENS")]
        [TestCase("Magical Girl Raising Project: Episodes Φ", "Magical Girl Raising Project", "Episodes Φ")]
        [TestCase("Magical Girl Raising Project: Restart (Part 1)", "Magical Girl Raising Project", "Restart (Part 1)")]
        [TestCase("Fullmetal Alchemist: The Land of Sand", "Fullmetal Alchemist", "The Land of Sand")]
        [TestCase("Lycoris Recoil: Ordinary Days (light novel)", "Lycoris Recoil", "Ordinary Days")]
        [TestCase("kyoto wraith: Days", "Kyoto Wraith", "Days")]
        [TestCase("The Melancholy of Haruhi Suzumiya", "Haruhi Suzumiya", null)]
        [TestCase("The Dragon Slayers!", "Slayers", null)]
        [TestCase("Kyoto Wraith: Vol. 3", "Kyoto Wraith", null)]
        [TestCase("Kyoto Wraith: Light Novel", "Kyoto Wraith", null)]
        [TestCase("Kyoto Wraith: Kyoto Wraith", "Kyoto Wraith", null)]
        [TestCase("Kyoto Wraith: Re", "Kyoto Wraith", null)]
        [TestCase("Kyoto Wraith:", "Kyoto Wraith", null)]
        [TestCase("Rokushin Tensa: Jobless Reincarnation: Jobless Reincarnation (Light Novel), Vol. 1", "Rokushin Tensa: Jobless Reincarnation", null)]
        [TestCase("Rokushin Tensa: Jobless Reincarnation (Light Novel), Vol. 1", "Rokushin Tensa: Jobless Reincarnation", null)]
        [TestCase("Rokushin Tensa: Jobless Reincarnation", "Rokushin Tensa: Jobless Reincarnation", null)]
        [TestCase("Rokushin Tensa: Jobless Reincarnation: Jobless Reincarnation", "Rokushin Tensa: Jobless Reincarnation", null)]
        [TestCase("Rokushin Tensa: Jobless Reincarnation: Boy Meets Girl, Compulsively", "Rokushin Tensa: Jobless Reincarnation", "Boy Meets Girl, Compulsively")]
        public void a_series_colon_prefix_is_cut_and_the_remainder_is_the_subtitle(string candidate, string seriesName, string expected)
        {
            Subtitles.Derive(null, candidate, null, seriesName, null, 1, trustedArtifactCandidate: true).Should().Be(expected);

            // Review fix (2026-09-24): an Audible/Google field is never cut.
            Subtitles.Derive(null, candidate, null, seriesName, null, 1).Should().BeNull();
        }

        // Review fix (2026-09-24): Audible/Google fields that open with the series name are product
        // or edition labels far more often than volume titles -- they keep the strict gate.
        [TestCase("Blade Arc Online Alternative Gun Gale Online", "Blade Arc Online")]
        [TestCase("Blade Arc Online Progressive Barcarolle of Froth", "Blade Arc Online")]
        [TestCase("Rokushin Tensa: Jobless Reincarnation Redundant Reincarnation", "Rokushin Tensa: Jobless Reincarnation")]
        [TestCase("Re:DAWN -Starting Life in Another World- Ex", "Re:Dawn")]
        [TestCase("Academy of the Chosen: Year 2", "Academy of the Chosen")]
        [TestCase("Overlord Unabridged Audiobook", "Overlord")]
        public void an_untrusted_candidate_opening_with_the_series_name_is_null(string candidate, string seriesName)
        {
            Subtitles.Derive(null, candidate, null, seriesName, null, 1).Should().BeNull();
        }

        // Edition words (audiobook, unabridged, audio) never make a full title, even from the catalogue.
        [TestCase("Overlord Unabridged Audiobook")]
        [TestCase("Overlord Audio Edition")]
        public void edition_words_after_the_series_name_are_not_a_full_title(string candidate)
        {
            Subtitles.IsFullTitle(candidate, "Overlord").Should().BeFalse();
            Subtitles.Derive(null, candidate, null, "Overlord", null, 1, trustedArtifactCandidate: true).Should().BeNull();
        }

        [Test]
        public void is_junk_without_the_full_title_allowance_rejects_a_full_title()
        {
            Subtitles.IsJunk("Scamp Does Not Sleep of Petite Devil Kohai", "Scamp Does Not Sleep").Should().BeFalse();
            Subtitles.IsJunk("Scamp Does Not Sleep of Petite Devil Kohai", "Scamp Does Not Sleep", allowFullTitle: false).Should().BeTrue();
        }

        // "Re:Dawn" is a whole-word prefix of its long alias; a candidate that IS that alias is still
        // no subtitle -- NamesSeries rejects it before the full-title rule is ever asked.
        [Test]
        public void a_candidate_that_is_the_long_re_dawn_alias_is_still_null()
        {
            Subtitles.Derive(null, "Re:DAWN -Starting Life in Another World-", null, "Re:Dawn", new[] { "Re:DAWN -Starting Life in Another World-" }, 1)
                .Should().BeNull();
        }

        [Test]
        public void is_junk_treats_a_blank_candidate_as_junk()
        {
            Subtitles.IsJunk(null, "Blade Arc Online").Should().BeTrue();
            Subtitles.IsJunk("   ", "Blade Arc Online").Should().BeTrue();
        }
    }
}
