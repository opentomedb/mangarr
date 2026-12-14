using System;
using System.Linq;
using NzbDrone.Core.Books;

namespace NzbDrone.Core.IndexerSearch.Definitions
{
    public class AuthorSearchCriteria : SearchCriteriaBase
    {
        // Search spellings (2026-12-04): the one other spelling a series search sends on torrent indexers --
        // the first stored alias that is searchable (the volume search's rule), whose words differ from the
        // name's and are not all already in it; null when none.
        public string SeriesAliasQuery
        {
            get
            {
                var aliases = Author?.Metadata?.Value?.Aliases;

                if (aliases == null)
                {
                    return null;
                }

                var nameWords = QueryWords(AuthorQuery);

                foreach (var alias in aliases)
                {
                    if (string.IsNullOrWhiteSpace(alias) || !BookSearchCriteria.IsSearchableAlias(alias, EditionLanguages.English))
                    {
                        continue;
                    }

                    var query = GetQueryTitle(alias);
                    var words = QueryWords(query);

                    if (!words.IsSubsetOf(nameWords))
                    {
                        return query;
                    }
                }

                return null;
            }
        }

        // Search spellings (2026-12-04): whether an alias adds no word to the name (a base-name / prefix alias). Shared
        // with the RSS series lookup so both read the rule the same way.
        public static bool AddsNoWordsTo(string alias, string name)
        {
            return QueryWords(GetQueryTitle(alias)).IsSubsetOf(QueryWords(GetQueryTitle(name)));
        }

        private static System.Collections.Generic.HashSet<string> QueryWords(string query)
        {
            return new System.Collections.Generic.HashSet<string>(
                query.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()),
                StringComparer.OrdinalIgnoreCase);
        }

        public override string ToString()
        {
            return $"[{Author.Name}]";
        }
    }
}
