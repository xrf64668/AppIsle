namespace AppIsle.Core;

public static class QuickSearch
{
    public static List<Entry> Find(IEnumerable<Entry> apps,Preferences state,string search,int limit=6)
    {
        string term=search.Trim();
        var pinned=state.Spaces.ElementAtOrDefault(state.SpaceIndex)?.Tiles.Select(t=>t.Key).ToHashSet()??[];
        int Rank(Entry app)
        {
            if(term.Length==0)return 0;
            if(app.Name.Equals(term,StringComparison.OrdinalIgnoreCase) ||
               app.ShortName.Equals(term,StringComparison.OrdinalIgnoreCase))return 0;
            if(app.Name.StartsWith(term,StringComparison.OrdinalIgnoreCase) ||
               app.ShortName.StartsWith(term,StringComparison.OrdinalIgnoreCase))return 1;
            return app.Name.Contains(term,StringComparison.OrdinalIgnoreCase)?2:3;
        }
        return apps.Where(a=>a.CanOpen && state.Matches(a,term)).OrderBy(Rank)
            .ThenByDescending(a=>state.RecordLaunches?state.LastLaunch.GetValueOrDefault(a.Key):default)
            .ThenByDescending(a=>pinned.Contains(a.Key))
            .ThenByDescending(a=>state.RecordLaunches?state.Launches.GetValueOrDefault(a.Key):0)
            .ThenBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase).Take(limit).ToList();
    }
}
