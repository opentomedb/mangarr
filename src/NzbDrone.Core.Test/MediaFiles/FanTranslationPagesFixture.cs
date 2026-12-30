using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MediaFiles
{
    [TestFixture]
    public class FanTranslationPagesFixture : CoreTest
    {
        // The archive's own name says official: its page folders do not overrule that, an outright marker does.
        [TestCase("Sample Series v05 (2023) (Digital) (group).cbz", "Ch.0061 - T (en) [Sample Group]", false)]
        [TestCase("Sample Series v05 (2023) (Digital) (group).cbz", "Sample Series 012 [Sample Scanlations]", true)]
        [TestCase("Sample Series v05.cbz", "Ch.0061 - T (en) [Sample Group]", true)]
        public void an_archive_named_as_an_official_copy_is_believed(string name, string folder, bool fan)
        {
            Directory.CreateDirectory(TempFolder);
            var path = Path.Combine(TempFolder, name);

            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using var entry = zip.CreateEntry($"{folder}/001.jpg").Open();
                entry.WriteByte(1);
            }

            FanTranslationPages.IsFanTranslation(path).Should().Be(fan);
        }

        private static IEnumerable<string> Pages(string folder, int count = 10)
        {
            return Enumerable.Range(1, count).Select(n => $"{folder}/{n:000}.jpg");
        }

        [TestCase("Vol.06 Ch.0051 - Deduction (en) [Sample Fanclub]")]
        [TestCase("Ch.0061 - Flexibility (en) [Sample Fanclub]")]
        [TestCase("Ch.0061.5 (pt-br) [Sample Group & Friends]")]
        [TestCase("Sample Series v05 (Fan translation)")]
        [TestCase("Sample Series 012 [Sample Scanlations]")]
        public void pages_that_name_a_fan_group_are_a_fan_translation(string folder)
        {
            FanTranslationPages.NamesFanGroup(Pages(folder)).Should().BeTrue();
        }

        // Official copies are often laid out by chapter too, and carry their release group in square brackets.
        [TestCase("Sample Series - c001 (v01) - p000 [Digital] [1r0n]")]
        [TestCase("Sample Series v03 (2200h) [Rurika] (Kodansha)")]
        [TestCase("Vol. 5 Ch. 41 - Cast Meeting")]
        [TestCase("MISSION 067.1")]
        [TestCase("Ch.0061 - Flexibility (en) [VIZ Media]")]
        [TestCase("Ch.0061 - Flexibility (en) [Digital]")]
        [TestCase("Sample v05 (Digital)/Ch.041 - T (en) [1r0n]")]
        [TestCase("Ch.0061 (en) [1r0n] [Digital]")]
        [TestCase("[Digital] Sample Ch. 5 (en) [danke-Empire]")]
        [TestCase("Ch.0061 - T (en) [MangaPlus]")]
        [TestCase("Ch.0061 - T (en) [K MANGA]")]
        [TestCase("Sample Series v01 (c2c) (Sample-Scans)")]
        [TestCase("Chapter 5 - The Scanner")]
        public void an_official_layout_is_not(string folder)
        {
            FanTranslationPages.NamesFanGroup(Pages(folder)).Should().BeFalse();
        }

        // One extra from a fan group inside an official volume does not make the volume a fan copy.
        [Test]
        public void a_few_fan_pages_in_an_official_volume_do_not_make_it_one()
        {
            FanTranslationPages.NamesFanGroup(Pages("Sample Series v05 (Digital)", 20).Concat(Pages("Ch.0061 - Extra (en) [Sample Fanclub]", 5))).Should().BeFalse();
        }

        [Test]
        public void no_pages_is_not_a_fan_translation()
        {
            FanTranslationPages.NamesFanGroup(new List<string>()).Should().BeFalse();
        }

        [Test]
        public void an_archive_is_read_by_its_page_entries()
        {
            var path = Path.Combine(TempFolder, "Sample Series v06.cbz");
            Directory.CreateDirectory(TempFolder);

            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var page in Pages("Vol.06 Ch.0051 - Deduction (en) [Sample Fanclub]"))
                {
                    using var entry = zip.CreateEntry(page).Open();
                    entry.WriteByte(1);
                }
            }

            FanTranslationPages.IsFanTranslation(path).Should().BeTrue();
        }

        [Test]
        public void an_unreadable_or_missing_file_is_not()
        {
            var path = Path.Combine(TempFolder, "broken.cbz");
            Directory.CreateDirectory(TempFolder);
            File.WriteAllText(path, "not a zip");

            FanTranslationPages.IsFanTranslation(path).Should().BeFalse();
            FanTranslationPages.IsFanTranslation(Path.Combine(TempFolder, "missing.cbz")).Should().BeFalse();
            FanTranslationPages.IsFanTranslation(null).Should().BeFalse();
        }
    }
}
