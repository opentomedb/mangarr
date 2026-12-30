using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Parser;

namespace NzbDrone.Core.Test.ParserTests
{
    [TestFixture]
    public class SpinOffNameFixture
    {
        [TestCase("Re:Dawn (The Moonlit Courier)", "The Moonlit Courier")]
        [TestCase("Elfin Trail (Elfin Girls)", "Elfin Girls")]
        [TestCase("Song of the Stars: Dawn (Song of the Stars: Dusk Is Near!)", "Song of the Stars: Dusk Is Near!")]
        public void a_story_named_in_parentheses_is_a_spin_off(string name, string expected)
        {
            SpinOffName.Of(name).Should().Be(expected);
        }

        // An edition, a format, a kind of book or a catalogue note is no name anything is released under.
        [TestCase("Re:Dawn")]
        [TestCase("Re:Dawn (Ex)")]
        [TestCase("Re:Dawn (2004)")]
        [TestCase("Re:Dawn (Second edition)")]
        [TestCase("Re:Dawn (Short story collections)")]
        [TestCase("Re:Dawn (Related volume)")]
        [TestCase("Re:Dawn (Light novel - side story)")]
        [TestCase("Re:Dawn (Tank\u014dbon editions)")]
        [TestCase("Re:Dawn (English-language volume list)")]
        [TestCase("Re:Dawn (Kadokawa Shoten and Viz Media version)")]
        [TestCase("Re:Dawn (Physical publication)")]
        [TestCase("Re:Dawn (Dark Horse volumes)")]
        [TestCase("Re:Dawn (Black & White chapter)")]
        [TestCase("Re:Dawn (Anime films)")]
        [TestCase("Re:Dawn (Again!) as a Courier Guild")]
        [TestCase("Re:Dawn (Hana Tsukino series)")]
        [TestCase("Re:Dawn (All-ages spinoff)")]
        [TestCase("(The Moonlit Courier)")]
        [TestCase("")]
        [TestCase(null)]
        public void anything_else_is_not(string name)
        {
            SpinOffName.Of(name).Should().BeNull();
        }
    }
}
