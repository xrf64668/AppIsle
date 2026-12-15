using AppIsle.Core;
using System.Text.Json;

int passed = 0;
void Check(bool ok, string name)
{
    if(!ok) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
    passed++;
}

var entries = new[]
{
    new Entry("code","Visual Studio Code",null), new Entry("git","Git",null),
    new Entry("music","Spotify",null), new Entry("unknown","Local",null), new Entry("chat","微信",null)
};
var state=new Preferences();
state.SeedSpaces(entries);
Check(state.Spaces.Count==3 && state.Spaces[1].Tiles.Count==3, "initial workspaces");
Check(state.Spaces[2].Tiles.Single().Key=="music", "entertainment");
Check(state.Group(entries[3])=="未分组", "unknown software");
Check(state.Matches(entries[0],"vs CODE") && state.Matches(entries[0],"写代码"), "search with aliases");
Check(Catalog.All.Count(p=>p.Matches("解压文件"))>=2,"catalog search by intent");
Check(Catalog.ForName("Git malicious") == null, "only exact matches get publisher links");
Check(Catalog.All.All(p=>p.Site.Scheme=="https" && !p.Site.IsLoopback && string.IsNullOrEmpty(p.Site.UserInfo)), "publisher URLs");
state.Assignments["git"]="我的工具";
Check(state.Group(entries[1])=="我的工具","manual grouping wins");
state.Record(entries[0]); state.Record(entries[1]); state.Record(entries[1]);
Check(state.Frequent(entries).First().Key=="git","frequent sort");
state.RecordLaunches=false; state.Record(entries[0]);
Check(state.Launches["code"]==1,"opt out of launch counting");
var work=state.Spaces[1];
work.Pin("git"); work.Pin("git");
Check(work.Tiles.Count==3,"no duplicate pins");
Check(work.Move("git",0) && work.Tiles.First().Key=="git" && !work.Move("git",-1),"reorder by key");
work.Pin("git").Color=4;
Check(state.Spaces[0].Pin("git").Color!=4, "workspace isolation");
state.SeedSpaces(entries);
Check(state.Spaces.Count==3,"seeding does not reset layout");
var rng=new Random(13);
foreach(var columns in new[]{4,8})
{
    var sizes=Enumerable.Range(0,90).Select(_=>(TileSize)rng.Next(4)).ToArray();
    var grid=TileGrid.Pack(sizes,columns).ToList();
    HashSet<(int,int)> cells=[];
    Check(grid.Count==sizes.Length && grid.All(c=>c.X+c.Width<=columns && c.X>=0),$"{columns}-column bounds");
    Check(grid.All(c=>Enumerable.Range(c.X,c.Width).All(x=>Enumerable.Range(c.Y,c.Height).All(y=>cells.Add((x,y))))), "no overlapping tiles");
}
string temp=Directory.CreateTempSubdirectory("appisle-tests-").FullName;
var dbFile=Path.Combine(temp,"library.db");
try
{
    var store=new LibraryStore(dbFile);
    Check(store.Load().Spaces.Count==0,"empty SQLite store");
    store.Save(state);
    var copy=store.Load();
    Check(JsonSerializer.Serialize(copy)==JsonSerializer.Serialize(state), "SQLite preferences roundtrip");
    copy.Launches.Clear(); store.Save(copy);
    Check(store.Load().Launches.Count==0,"forget history");
    Check(Catalog.All.All(p=>Path.GetDirectoryName(Catalog.Plan(temp,p))==temp),"install plans remain under selected root");
    Check(Directory.GetDirectories(temp).Length==0,"planning does not create directories");
}
finally
{
    File.Delete(dbFile);
    Directory.Delete(temp);
}
Console.WriteLine($"{passed} checks passed.");
