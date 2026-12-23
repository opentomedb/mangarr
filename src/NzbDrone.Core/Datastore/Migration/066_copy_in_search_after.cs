using FluentMigrator;
using NzbDrone.Core.Datastore.Migration.Framework;

namespace NzbDrone.Core.Datastore.Migration
{
    [Migration(066)]
    public class copy_in_search_after : NzbDroneMigrationBase
    {
        protected override void MainDbUpgrade()
        {
            // Held-import retry (2026-12-21): the "search on add" a held light novel still owes, kept
            // on the entry so a first check that fails does not lose it. Additive, defaulted; the
            // previous image ignores the column (rollback is image-only).
            Alter.Table("Authors").AddColumn("CopyInSearchAfter").AsBoolean().NotNullable().WithDefaultValue(false);
        }
    }
}
