// Editing Frankie Jones 3D levels: what UDB needs besides the map format.
// UDB works on WAD files; a level here is a .json file of its own.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Config;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Types;

namespace CodeImp.DoomBuilder.IO
{
	internal static class FjonesSupport
	{
		public const string CONFIG_FILE = "FrankieJones_JSON.cfg";
		private const string DATA_SETTING = "fjones.datadir";

		// A Frankie Jones level is what is open.
		public static bool IsActive
		{
			get { return General.Map != null && General.Map.Config != null && General.Map.Config.FormatInterface == FjonesMapSetIO.FORMAT_NAME; }
		}

		public static bool IsLevelFile(string path)
		{
			return !string.IsNullOrEmpty(path) && (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
				|| path.IndexOf(".json.autosave", StringComparison.OrdinalIgnoreCase) >= 0);
		}

		public static string AutosavePath(string path)
		{
			string folder = Path.Combine(Path.GetTempPath(), "udb-fjones", "autosave");
			Directory.CreateDirectory(folder);
			return Path.Combine(folder, Path.GetFileName(path));
		}

		public static MapOptions NewOptions()
		{
			MapOptions options = new MapOptions();
			options.ConfigFile = CONFIG_FILE;
			options.CurrentName = "MAP01";
			return options;
		}

		// The textures, floors and sprites of the game, taken from the data folder next
		// to the level (data/maps/level01.json -> data), or the one used last.
		public static DataLocationList Resources(DataLocationList mapresources, string levelpath)
		{
			DataLocationList result = new DataLocationList(mapresources);
			string data = null;
			if(!string.IsNullOrEmpty(levelpath))
			{
				DirectoryInfo dir = new FileInfo(levelpath).Directory;
				for(int i = 0; i < 2 && dir != null && data == null; i++, dir = dir.Parent)
					if(IsDataDir(dir.FullName)) data = dir.FullName;
			}
			if(data == null)
			{
				string last = General.Settings.ReadSetting(DATA_SETTING, "");
				if(IsDataDir(last)) data = last;
			}
			if(data == null)
			{
				General.ErrorLogger.Add(ErrorType.Warning, "No Frankie Jones data folder (with textures and flats) was found "
					+ "next to the level, so its pictures are missing. Open a level from the game's data/maps folder.");
				return result;
			}

			General.Settings.WriteSetting(DATA_SETTING, data);
			result.Add(Folder(data));
			try { result.Add(Folder(MakeExtras(data))); }
			catch(IOException e) { General.ErrorLogger.Add(ErrorType.Warning, "Could not prepare the grate pictures: " + e.Message); }
			return result;
		}

		private static bool IsDataDir(string path)
		{
			return !string.IsNullOrEmpty(path) && Directory.Exists(Path.Combine(path, "textures"))
				&& Directory.Exists(Path.Combine(path, "flats"));
		}

		private static DataLocation Folder(string path)
		{
			return new DataLocation(DataLocation.RESOURCE_DIRECTORY, path, false, false, false, null);
		}

		// Grates are sprites in the game but middle textures in the editor, and "sky"
		// is a ceiling with no picture. Both go into a folder of their own.
		private static string MakeExtras(string data)
		{
			string extras = Path.Combine(Path.GetTempPath(), "udb-fjones");
			string textures = Path.Combine(extras, "textures");
			string flats = Path.Combine(extras, "flats");
			Directory.CreateDirectory(textures);
			Directory.CreateDirectory(flats);

			string sprites = Path.Combine(data, "sprites");
			if(Directory.Exists(sprites))
				foreach(string file in Directory.GetFiles(sprites, "mid_*.png"))
					File.Copy(file, Path.Combine(textures, Path.GetFileName(file)), true);

			using(System.Drawing.Bitmap sky = new System.Drawing.Bitmap(64, 64))
			{
				using(System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(sky))
					g.Clear(System.Drawing.Color.FromArgb(96, 144, 216));
				sky.Save(Path.Combine(flats, "sky.png"), System.Drawing.Imaging.ImageFormat.Png);
			}
			return extras;
		}

		// Writes the level. The file is replaced only once the new one is complete.
		public static bool Save(FjonesMapSetIO io, MapSet map, string path)
		{
			try
			{
				byte[] bytes = io.Serialize(map);
				string temp = path + ".tmp";
				File.WriteAllBytes(temp, bytes);
				if(File.Exists(path)) File.Replace(temp, path, null);
				else File.Move(temp, path);
				return true;
			}
			catch(Exception e)
			{
				General.ErrorLogger.Add(ErrorType.Error, "Could not save the level: " + e.Message);
				if(!BatchMode) General.ShowErrorMessage("Could not save the level:\n\n" + e.Message, MessageBoxButtons.OK);
				return false;
			}
		}

		#region ================== Batch check

		// For testing: with FJ_ROUNDTRIP="folder with levels|output folder" set, opens
		// every level, saves it to the output folder, writes report.txt there and quits.
		public static bool BatchMode { get; private set; }

		// Splits every line that carries a switch or a decal, draws a room in open
		// space, and changes a few values: the edits most likely to lose something.
		private static string Edit()
		{
			MapSet map = General.Map.Map;
			map.BeginAddRemove();
			int split = 0;
			foreach(Linedef line in map.Linedefs.ToList())
			{
				bool placed = false;
				foreach(Sidedef s in new[] { line.Front, line.Back })
					if(s != null && s.Fields.ContainsKey("fj_edge")) placed = true;
				if(!placed) continue;
				Geometry.Vector2D a = line.Start.Position, b = line.End.Position;
				double x = Math.Round((a.x + b.x) / 2), y = Math.Round((a.y + b.y) / 2);
				// only where the middle is exactly on the line
				if(Math.Abs((b.x - a.x) * (y - a.y) - (b.y - a.y) * (x - a.x)) > 0.001 || line.Length < 4) continue;
				line.Split(map.CreateVertex(new Geometry.Vector2D(x, y)));
				split++;
			}
			map.EndAddRemove();
			map.Update();

			double right = map.Vertices.Max(v => v.Position.x) + 256;
			List<Geometry.DrawnVertex> room = new List<Geometry.DrawnVertex>();
			foreach(double[] p in new[] { new[] { 0.0, 0 }, new[] { 0.0, 256 }, new[] { 256.0, 256 }, new[] { 256.0, 0 }, new[] { 0.0, 0 } })
			{
				Geometry.DrawnVertex v = new Geometry.DrawnVertex();
				v.pos = new Geometry.Vector2D(right + p[0], p[1]);
				v.stitch = true;
				v.stitchline = true;
				room.Add(v);
			}
			bool drawn = Geometry.Tools.DrawLines(room);
			map.Update();

			Sector first = map.Sectors.First();
			first.FloorHeight += 8;
			first.Fields["damage"] = new UniValue(UniversalType.Integer, 5);
			return "split " + split + " lines, drew a room: " + drawn;
		}

		// A level made from nothing: one room with a player in it.
		private static void NewLevel(string path, StringBuilder report)
		{
			if(!General.NewMapWithOptions(NewOptions())) { report.AppendLine("new level: FAILED to create"); return; }
			List<Geometry.DrawnVertex> room = new List<Geometry.DrawnVertex>();
			foreach(double[] p in new[] { new[] { 0.0, 0 }, new[] { 0.0, 256 }, new[] { 256.0, 256 }, new[] { 256.0, 0 }, new[] { 0.0, 0 } })
			{
				Geometry.DrawnVertex v = new Geometry.DrawnVertex();
				v.pos = new Geometry.Vector2D(p[0], p[1]);
				v.stitch = true;
				v.stitchline = true;
				room.Add(v);
			}
			Geometry.Tools.DrawLines(room);
			Thing player = General.Map.Map.CreateThing();
			int type = General.Map.Config.ThingTypes.First(t => t.Value.Title == "player").Key;
			player.Update(type, 128, 128, 0, 90, 0, 0, 1.0, 1.0, new Dictionary<string, bool>(StringComparer.Ordinal), 0, 0, 0,
				new int[Linedef.NUM_ARGS]);
			General.Map.Map.Update();
			report.AppendLine("new level: " + (General.Map.SaveMap(path, SavePurpose.AsNewFile) ? "saved" : "FAILED to save"));
			foreach(ErrorItem error in General.ErrorLogger.GetErrors(0)) report.AppendLine("    " + error.Description);
		}

		public static bool RunBatch()
		{
			string spec = Environment.GetEnvironmentVariable("FJ_ROUNDTRIP");
			if(string.IsNullOrEmpty(spec)) return false;
			BatchMode = true;
			string[] parts = spec.Split('|');
			StringBuilder report = new StringBuilder();
			Directory.CreateDirectory(parts[1]);
			try
			{
				foreach(string file in Directory.GetFiles(parts[0], "*.json").OrderBy(f => f))
				{
					string name = Path.GetFileName(file);
					General.OpenMapFileWithOptions(file, NewOptions());
					if(General.Map == null || General.Map.Map == null)
					{
						report.AppendLine(name + ": FAILED to open");
						foreach(ErrorItem error in General.ErrorLogger.GetErrors(0)) report.AppendLine("    " + error.Description);
						continue;
					}
					if(Environment.GetEnvironmentVariable("FJ_EDIT") != null) report.AppendLine("    " + Edit());
					bool saved = General.Map.SaveMap(Path.Combine(parts[1], name), SavePurpose.AsNewFile);
					report.AppendLine(name + ": " + (saved ? "saved" : "FAILED to save") + ", "
						+ General.Map.Map.Sectors.Count + " sectors, " + General.Map.Map.Things.Count + " things");
					List<ErrorItem> errors = General.ErrorLogger.GetErrors(0).ToList();
					foreach(ErrorItem error in errors.Take(10)) report.AppendLine("    " + error.Description);
					if(errors.Count > 10) report.AppendLine("    ... " + (errors.Count - 10) + " more");
					File.WriteAllText(Path.Combine(parts[1], "report.txt"), report.ToString());
				}
			}
			catch(Exception e)
			{
				report.AppendLine("STOPPED: " + e);
			}
			try { NewLevel(Path.Combine(parts[1], "new.json"), report); }
			catch(Exception e) { report.AppendLine("new level: STOPPED: " + e); }
			File.WriteAllText(Path.Combine(parts[1], "report.txt"), report.ToString());
			if(General.Map != null) General.Map.IsChanged = false; // nothing to ask about
			General.CloseMap();
			return true;
		}

		#endregion
	}
}
