// Map format "Frankie Jones 3D level JSON": the source format of the game's
// levels, documented in its tools/mapbuild.py.
//
// A level is a list of sectors, each a polygon with its own points, plus things.
// UDB works with shared vertices, lines and sides, so reading splits the
// polygons into those (as mapbuild.py does) and writing traces them back.
//
// Where things are kept while a map is open:
//   - heights, light, floor and ceiling flats, tags, wall textures and texture
//     offsets are UDB's own properties;
//   - every other key of a sector, edge or thing is a custom field of the same
//     name (lists and objects as JSON text), so unknown keys survive;
//   - fields starting with "fj_" remember how the file was laid out, so that an
//     unedited map is written back as it was.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Types;

namespace CodeImp.DoomBuilder.IO
{
	internal class FjonesMapSetIO : MapSetIO
	{
		public const string FORMAT_NAME = "FjonesMapSetIO";
		public const string LUMP_NAME = "FJSON";
		private const long DEFAULT_LIGHT = 160;
		private const long DEFAULT_DECAL_Z = 48;

		// The file's top level object. Kept here for as long as the map is open.
		private FjObject root;

		// The "lines" that are in no sector, with their places in the list.
		private readonly List<KeyValuePair<int, FjObject>> outside = new List<KeyValuePair<int, FjObject>>();

		public FjonesMapSetIO(WAD wad, MapManager manager) : base(wad, manager)
		{
			// What a new level starts with; reading one replaces it.
			root = (FjObject)FjJson.Parse("{\"name\":\"Untitled\",\"sky\":\"sky1\",\"defaults\":{\"floortex\":\"floor1\","
				+ "\"ceiltex\":\"ceil1\",\"wall\":\"concrete1\",\"light\":160},\"sectors\":[],\"things\":[]}");
		}

		public FjObject Root { get { return root; } }

		#region ================== Limits

		public override int MaxSidedefs { get { return int.MaxValue; } }
		public override int MaxVertices { get { return ushort.MaxValue; } }
		public override int MaxLinedefs { get { return ushort.MaxValue; } }
		public override int MaxSectors { get { return ushort.MaxValue; } }
		public override int MaxThings { get { return ushort.MaxValue; } }
		public override int MinTextureOffset { get { return short.MinValue; } }
		public override int MaxTextureOffset { get { return short.MaxValue; } }
		public override int VertexDecimals { get { return 0; } }
		public override string DecimalsFormat { get { return "0"; } }
		public override bool HasLinedefTag { get { return false; } }
		public override bool HasThingTag { get { return true; } }
		public override bool HasThingAction { get { return false; } }
		public override bool HasCustomFields { get { return true; } }
		public override bool HasThingHeight { get { return false; } }
		public override bool HasActionArgs { get { return false; } }
		public override bool HasMixedActivations { get { return false; } }
		public override bool HasPresetActivations { get { return false; } }
		public override bool HasBuiltInActivations { get { return false; } }
		public override bool HasNumericLinedefFlags { get { return false; } }
		public override bool HasNumericThingFlags { get { return false; } }
		public override bool HasNumericLinedefActivations { get { return false; } }
		public override int MaxTag { get { return ushort.MaxValue; } }
		public override int MinTag { get { return 0; } }
		public override int MaxAction { get { return 0; } }
		public override int MinAction { get { return 0; } }
		public override int MaxArgument { get { return 0; } }
		public override int MinArgument { get { return 0; } }
		public override int MaxEffect { get { return 0; } }
		public override int MinEffect { get { return 0; } }
		public override int MaxBrightness { get { return 255; } }
		public override int MinBrightness { get { return 0; } }
		public override int MaxThingType { get { return short.MaxValue; } }
		public override int MinThingType { get { return 1; } }
		public override float MaxCoordinate { get { return short.MaxValue; } }
		public override float MinCoordinate { get { return short.MinValue; } }
		public override int MaxThingAngle { get { return int.MaxValue; } }
		public override int MinThingAngle { get { return int.MinValue; } }
		public override Dictionary<MapElementType, Dictionary<string, UniversalType>> UIFields { get { return uifields; } }

		#endregion

		#region ================== Values and fields

		private struct Point : IEquatable<Point>
		{
			public readonly int X, Y;
			public Point(int x, int y) { X = x; Y = y; }
			public bool Equals(Point o) { return X == o.X && Y == o.Y; }
			public override bool Equals(object o) { return o is Point && Equals((Point)o); }
			public override int GetHashCode() { return unchecked(X * 73856093 ^ Y * 19349663); }
			public override string ToString() { return X + "," + Y; }
		}

		private static long AsLong(object value, long fallback)
		{
			if(value is long) return (long)value;
			if(value is int) return (int)value;
			if(value is double) return (long)Math.Round((double)value);
			return fallback;
		}

		private static double AsDouble(object value, double fallback)
		{
			if(value is long) return (long)value;
			if(value is int) return (int)value;
			if(value is double) return (double)value;
			return fallback;
		}

		private static string AsString(object value)
		{
			return value as string;
		}

		private static FjObject AsObject(object value, string where)
		{
			FjObject obj = value as FjObject;
			if(obj == null) throw new InvalidDataException(where + " must be an object.");
			return obj;
		}

		private static List<object> AsList(object value, string where)
		{
			List<object> list = value as List<object>;
			if(list == null) throw new InvalidDataException(where + " must be a list.");
			return list;
		}

		private static void SetField(MapElement element, string key, object value)
		{
			UniValue v;
			if(value is bool) v = new UniValue(UniversalType.Boolean, (bool)value);
			else if(value is long && (long)value >= int.MinValue && (long)value <= int.MaxValue) v = new UniValue(UniversalType.Integer, (int)(long)value);
			else if(value is double) v = new UniValue(UniversalType.Float, (double)value);
			else if(value is string && !LooksLikeJson((string)value)) v = new UniValue(UniversalType.String, (string)value);
			else v = new UniValue(UniversalType.String, FjJson.Write(value));
			element.Fields[key] = v;
		}

		private static bool LooksLikeJson(string s)
		{
			return s == "null" || (s.Length > 0 && (s[0] == '[' || s[0] == '{'));
		}

		private static object GetField(MapElement element, string key)
		{
			UniValue v;
			if(!element.Fields.TryGetValue(key, out v)) return null;
			if(v.Value is int) return (long)(int)v.Value;
			string s = v.Value as string;
			if(s != null && LooksLikeJson(s))
			{
				try { return FjJson.Parse(s); }
				catch(InvalidDataException e) { throw new InvalidDataException("Field \"" + key + "\" is not valid JSON: " + e.Message); }
			}
			return v.Value;
		}

		private static string GetText(MapElement element, string key)
		{
			UniValue v;
			return element.Fields.TryGetValue(key, out v) ? v.Value as string : null;
		}

		#endregion

		#region ================== Reading

		// An edge of a sector's polygon, or a piece of one, with the sector on its right.
		private class Edge
		{
			public Point A, B;          // direction with the sector on the right
			public Point From, To;      // the whole edge this is a piece of
			public Point Emit;          // the point of the file this edge's attributes were on
			public int Sector;
			public FjObject Raw;        // the edge's attributes as in the file, or null
			public string HoleWall;     // "wall" of a hole written as an object
			public bool Split;          // Emit is not in the file: added where another sector has a point
			public string Loop;         // on one edge of each loop: "order:x,y" of its first point
			public bool Reversed;       // the file winds this loop the other way round
			public int LoopId;
			public Point? Via;          // the loop passes B more than once: where it goes next
		}

		public override MapSet Read(MapSet map, string mapname)
		{
			Lump lump = wad.FindLump(LUMP_NAME);
			if(lump == null) throw new InvalidDataException("The map has no level data.");
			lump.Stream.Seek(0, SeekOrigin.Begin);
			byte[] bytes = new byte[lump.Stream.Length];
			int read = 0;
			while(read < bytes.Length)
			{
				int n = lump.Stream.Read(bytes, read, bytes.Length - read);
				if(n <= 0) break;
				read += n;
			}

			root = AsObject(FjJson.Parse(new UTF8Encoding(false).GetString(bytes, 0, read).TrimStart('﻿')), "The level");
			FjObject defaults = root["defaults"] as FjObject ?? new FjObject();
			List<object> rawsectors = AsList(root["sectors"], "\"sectors\"");

			List<FjObject> merged = new List<FjObject>();
			List<Sector> sectors = new List<Sector>();
			foreach(object o in rawsectors)
			{
				FjObject s = AsObject(o, "Each sector");
				merged.Add(Merge(defaults, s));
				sectors.Add(ReadSector(map, s, merged[merged.Count - 1]));
			}

			List<Edge> edges = SplitEdges(ReadEdges(rawsectors));
			MarkPinches(edges);
			Dictionary<Point, Vertex> vertices = new Dictionary<Point, Vertex>();
			BuildLines(map, edges, sectors, merged, vertices);
			ReadFreeLines(map, sectors, rawsectors, vertices);
			ReadThings(map);

			return map;
		}

		private static FjObject Merge(FjObject defaults, FjObject s)
		{
			FjObject m = new FjObject();
			foreach(string k in defaults.Keys) m[k] = defaults[k];
			foreach(string k in s.Keys) m[k] = s[k];
			string lockname = AsString(s["lock"]);
			string face = lockname == "red" ? "doorred" : lockname == "yellow" ? "dooryel" : lockname == "blue" ? "doorblue" : null;
			if(face != null)
			{
				if(!s.Has("upper")) m["upper"] = face;
				if(!s.Has("wall")) m["wall"] = lockname == "red" ? "trakred" : lockname == "yellow" ? "trakyel" : "trakblue";
			}
			return m;
		}

		private Sector ReadSector(MapSet map, FjObject raw, FjObject merged)
		{
			Sector s = map.CreateSector();
			s.FloorHeight = (int)AsLong(merged["floor"], 0);
			s.CeilHeight = (int)AsLong(merged["ceil"], 128);
			s.Brightness = (int)AsLong(merged["light"], DEFAULT_LIGHT);
			s.Tag = (int)AsLong(raw["tag"], 0);
			s.SetFloorTexture(AsString(merged["floortex"]) ?? "-");
			s.SetCeilTexture(AsString(merged["ceiltex"]) ?? "-");

			foreach(string key in raw.Keys)
			{
				if(IsNativeSectorKey(key) || key == "poly" || key == "holes") continue;
				SetField(s, key, raw[key]);
			}
			SetField(s, "fj_keys", string.Join(" ", raw.Keys.ToArray()));
			return s;
		}

		private static bool IsNativeSectorKey(string key)
		{
			return key == "floor" || key == "ceil" || key == "floortex" || key == "ceiltex" || key == "light" || key == "tag";
		}

		private static Point ReadPoint(object o, string where)
		{
			List<object> p = AsList(o, where);
			if(p.Count < 2 || !(p[0] is long) || !(p[1] is long))
				throw new InvalidDataException(where + ": coordinates must be whole numbers.");
			long x = (long)p[0], y = (long)p[1];
			if(x < short.MinValue || x > short.MaxValue || y < short.MinValue || y > short.MaxValue)
				throw new InvalidDataException(where + ": coordinates must be between -32768 and 32767.");
			return new Point((int)x, (int)y);
		}

		private static List<Edge> ReadEdges(List<object> rawsectors)
		{
			List<Edge> edges = new List<Edge>();
			int loopid = 0;
			for(int si = 0; si < rawsectors.Count; si++)
			{
				FjObject s = (FjObject)rawsectors[si];
				string where = "Sector " + si;
				List<KeyValuePair<List<object>, string>> loops = new List<KeyValuePair<List<object>, string>>();
				loops.Add(new KeyValuePair<List<object>, string>(AsList(s["poly"], where + " \"poly\""), null));
				if(s.Has("holes"))
				{
					foreach(object h in AsList(s["holes"], where + " \"holes\""))
					{
						FjObject ho = h as FjObject;
						if(ho != null) loops.Add(new KeyValuePair<List<object>, string>(AsList(ho["poly"], where + " hole"), AsString(ho["wall"])));
						else loops.Add(new KeyValuePair<List<object>, string>(AsList(h, where + " hole"), null));
					}
				}

				for(int li = 0; li < loops.Count; li++)
				{
					List<object> pts = loops[li].Key;
					int n = pts.Count;
					if(n < 3) throw new InvalidDataException(where + ": a polygon needs at least 3 points.");
					Point[] c = new Point[n];
					FjObject[] attrs = new FjObject[n];
					for(int i = 0; i < n; i++)
					{
						c[i] = ReadPoint(pts[i], where);
						List<object> p = (List<object>)pts[i];
						if(p.Count > 2) attrs[i] = AsObject(p[2], where + " edge attributes");
					}

					long area = 0;
					for(int i = 0; i < n; i++)
						area += (long)c[i].X * c[(i + 1) % n].Y - (long)c[(i + 1) % n].X * c[i].Y;

					// The sector must lie on the right of each edge: outer loops clockwise, holes not.
					bool reversed = (area < 0) == (li > 0);
					for(int i = 0; i < n; i++)
					{
						Edge e = new Edge();
						e.A = reversed ? c[(i + 1) % n] : c[i];
						e.B = reversed ? c[i] : c[(i + 1) % n];
						e.From = e.A;
						e.To = e.B;
						e.Emit = c[i];
						e.Sector = si;
						e.Raw = attrs[i];
						e.HoleWall = loops[li].Value;
						e.Reversed = reversed;
						e.LoopId = loopid;
						if(i == 0) e.Loop = li + ":" + c[0];
						edges.Add(e);
					}
					loopid++;
				}
			}
			return edges;
		}

		// Splits edges at points of other edges lying on them (T-junctions).
		private static List<Edge> SplitEdges(List<Edge> edges)
		{
			HashSet<Point> unique = new HashSet<Point>();
			foreach(Edge e in edges) { unique.Add(e.A); unique.Add(e.B); }
			Point[] byx = unique.OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
			int[] xs = byx.Select(p => p.X).ToArray();

			List<Edge> result = new List<Edge>();
			foreach(Edge e in edges)
			{
				long dx = e.B.X - e.A.X, dy = e.B.Y - e.A.Y;
				long length2 = dx * dx + dy * dy;
				int minx = Math.Min(e.A.X, e.B.X), maxx = Math.Max(e.A.X, e.B.X);
				int first = Array.BinarySearch(xs, minx);
				if(first < 0) first = ~first;
				while(first > 0 && xs[first - 1] == minx) first--;

				List<KeyValuePair<long, Point>> inner = new List<KeyValuePair<long, Point>>();
				for(int i = first; i < byx.Length && byx[i].X <= maxx; i++)
				{
					Point p = byx[i];
					long px = p.X - e.A.X, py = p.Y - e.A.Y;
					if(p.Equals(e.A) || p.Equals(e.B) || dx * py - dy * px != 0) continue;
					long t = dx * px + dy * py;
					if(t > 0 && t < length2) inner.Add(new KeyValuePair<long, Point>(t, p));
				}
				if(inner.Count == 0) { result.Add(e); continue; }

				List<Point> chain = new List<Point> { e.A };
				chain.AddRange(inner.OrderBy(kv => kv.Key).Select(kv => kv.Value));
				chain.Add(e.B);
				for(int i = 0; i + 1 < chain.Count; i++)
				{
					Edge piece = new Edge();
					piece.A = chain[i];
					piece.B = chain[i + 1];
					piece.From = e.From;
					piece.To = e.To;
					piece.Emit = e.Reversed ? piece.B : piece.A;
					piece.Sector = e.Sector;
					piece.Raw = e.Raw;
					piece.HoleWall = e.HoleWall;
					piece.Reversed = e.Reversed;
					piece.LoopId = e.LoopId;
					piece.Split = !piece.Emit.Equals(e.Emit);
					if(!piece.Split) piece.Loop = e.Loop;
					result.Add(piece);
				}
			}
			return result;
		}

		private static void MarkPinches(List<Edge> edges)
		{
			foreach(IGrouping<int, Edge> group in edges.GroupBy(e => e.LoopId))
			{
				// In the direction with the sector on the right.
				List<Edge> loop = group.ToList();
				if(loop[0].Reversed) loop.Reverse();
				HashSet<Point> pinched = new HashSet<Point>(loop.GroupBy(e => e.B).Where(g => g.Count() > 1).Select(g => g.Key));
				if(pinched.Count == 0) continue;
				for(int i = 0; i < loop.Count; i++)
					if(pinched.Contains(loop[i].B)) loop[i].Via = loop[(i + 1) % loop.Count].B;
			}
		}

		private static Vertex GetVertex(MapSet map, Dictionary<Point, Vertex> vertices, Point p)
		{
			Vertex v;
			if(!vertices.TryGetValue(p, out v))
			{
				v = map.CreateVertex(new Vector2D(p.X, p.Y));
				vertices[p] = v;
			}
			return v;
		}

		private void BuildLines(MapSet map, List<Edge> edges, List<Sector> sectors, List<FjObject> merged,
			Dictionary<Point, Vertex> vertices)
		{
			Dictionary<KeyValuePair<Point, Point>, int> bydir = new Dictionary<KeyValuePair<Point, Point>, int>();
			for(int i = 0; i < edges.Count; i++)
			{
				KeyValuePair<Point, Point> key = new KeyValuePair<Point, Point>(edges[i].A, edges[i].B);
				if(bydir.ContainsKey(key))
					throw new InvalidDataException("Sectors " + edges[bydir[key]].Sector + " and " + edges[i].Sector
						+ " overlap along (" + edges[i].A + ") - (" + edges[i].B + ").");
				bydir[key] = i;
			}

			bool[] used = new bool[edges.Count];
			for(int i = 0; i < edges.Count; i++)
			{
				if(used[i]) continue;
				used[i] = true;
				Edge fe = edges[i], be = null;
				int back;
				if(bydir.TryGetValue(new KeyValuePair<Point, Point>(fe.B, fe.A), out back))
				{
					be = edges[back];
					if(be.Sector == fe.Sector)
						throw new InvalidDataException("Sector " + fe.Sector + " touches itself along (" + fe.A + ") - (" + fe.B + ").");
					used[back] = true;
				}

				Linedef line = map.CreateLinedef(GetVertex(map, vertices, fe.A), GetVertex(map, vertices, fe.B));
				bool illusory = be != null && (Flag(fe.Raw, "illusory") || Flag(be.Raw, "illusory"));
				ReadSide(map, line, true, fe, be == null ? (int?)null : be.Sector, sectors, merged, illusory);
				if(be != null) ReadSide(map, line, false, be, fe.Sector, sectors, merged, illusory);

				bool door = be == null && AsString(merged[fe.Sector]["type"]) == "door";
				line.SetFlag("twosided", be != null);
				line.SetFlag("blocking", be == null);
				line.SetFlag("dontpegtop", Flag(fe.Raw, "unpeg_upper") || (be != null && Flag(be.Raw, "unpeg_upper")));
				line.SetFlag("dontpegbottom", door || Flag(fe.Raw, "unpeg_lower") || (be != null && Flag(be.Raw, "unpeg_lower")));
			}
		}

		private static bool Flag(FjObject raw, string key)
		{
			return raw != null && raw[key] is bool && (bool)raw[key];
		}

		// Wall textures for the side facing into sector s: what mapbuild.py gives it.
		// "attrs" are the edge's own; neighbour is null for a solid wall.
		private static string[] Resolve(FjObject attrs, string holewall, FjObject s, FjObject neighbour, bool illusory)
		{
			string high = "-", mid = "-", low = "-";
			string tex = (attrs != null ? AsString(attrs["tex"]) : null) ?? holewall ?? AsString(s["wall"]);
			if(neighbour == null || illusory) mid = Plain(tex);
			if(neighbour != null)
			{
				high = Plain(Part("upper", attrs, neighbour, s));
				low = Plain(Part("lower", attrs, neighbour, s));
				string grate = attrs != null ? AsString(attrs["mid"]) : null;
				if(!illusory && grate != null) mid = grate;
			}
			return new[] { high, mid, low };
		}

		private static string Part(string part, FjObject attrs, FjObject n, FjObject s)
		{
			return (attrs != null ? AsString(attrs[part]) : null) ?? AsString(n[part]) ?? AsString(s[part])
				?? AsString(n["wall"]) ?? AsString(s["wall"]);
		}

		// Textures with a switch or button painted on are drawn as the plain wall.
		private static string Plain(string tex)
		{
			if(string.IsNullOrEmpty(tex)) return "-";
			if(tex.Length > 2 && (tex.StartsWith("sw", StringComparison.Ordinal) || tex.StartsWith("bt", StringComparison.Ordinal)))
			{
				switch(tex.Substring(2))
				{
					case "brick": return "brick1";
					case "conc": return "concrete1";
					case "metal": return "metal1";
					case "stone": return "stone1";
					case "tech": return "tech1";
				}
			}
			return tex;
		}

		private static bool IsNativeEdgeKey(string key)
		{
			return key == "tex" || key == "upper" || key == "lower" || key == "mid" || key == "xoff" || key == "yoff";
		}

		private static void ReadSide(MapSet map, Linedef line, bool front, Edge e, int? neighbour,
			List<Sector> sectors, List<FjObject> merged, bool illusory)
		{
			Sidedef side = map.CreateSidedef(line, front, sectors[e.Sector]);
			FjObject attrs = e.Raw;
			string[] tex = Resolve(attrs, e.HoleWall, merged[e.Sector], neighbour == null ? null : merged[neighbour.Value], illusory);
			side.SetTextureHigh(tex[0]);
			side.SetTextureMid(tex[1]);
			side.SetTextureLow(tex[2]);

			if(attrs != null)
			{
				side.OffsetX = (int)AsLong(attrs["xoff"], 0);
				side.OffsetY = (int)AsLong(attrs["yoff"], 0);
				FjObject named = new FjObject(); // the textures as written, to write them back the same
				foreach(string key in attrs.Keys)
				{
					if(key == "tex" || key == "upper" || key == "lower" || key == "mid") named[key] = attrs[key];
					else if(!IsNativeEdgeKey(key)) SetField(side, key, attrs[key]);
				}
				SetField(side, "fj_keys", string.Join(" ", attrs.Keys.ToArray()));
				if(named.Count > 0) SetField(side, "fj_tex", named);

				// Decals and switches are placed along the whole edge: remember which one that was.
				if(attrs.Has("decals") || attrs.Has("switch") || attrs.Has("button"))
					SetField(side, "fj_edge", e.From + "," + e.To);
			}
			if(e.HoleWall != null) SetField(side, "fj_holewall", e.HoleWall);
			if(e.Split) SetField(side, "fj_split", e.Emit.ToString());
			if(e.Loop != null) SetField(side, "fj_loop", e.Loop);
			if(e.Reversed) SetField(side, "fj_rev", true);
			if(e.Via != null) SetField(side, "fj_via", e.Via.Value.ToString());
		}

		// The map's "lines": lines inside a room, with the same sector on both sides.
		private void ReadFreeLines(MapSet map, List<Sector> sectors, List<object> rawsectors, Dictionary<Point, Vertex> vertices)
		{
			if(!root.Has("lines")) return;
			List<object> lines = AsList(root["lines"], "\"lines\"");
			outside.Clear(); // in no sector: kept as they are
			for(int i = 0; i < lines.Count; i++)
			{
				FjObject fl = AsObject(lines[i], "Each of \"lines\"");
				Point a = ReadPoint(fl["a"], "\"lines\""), b = ReadPoint(fl["b"], "\"lines\"");
				int si = SectorAt(rawsectors, (a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);
				if(si < 0 || a.Equals(b)) { outside.Add(new KeyValuePair<int, FjObject>(i, fl)); continue; }

				Linedef line = map.CreateLinedef(GetVertex(map, vertices, a), GetVertex(map, vertices, b));
				for(int k = 0; k < 2; k++)
				{
					Sidedef side = map.CreateSidedef(line, k == 0, sectors[si]);
					side.SetTextureHigh("-");
					side.SetTextureMid(AsString(fl["mid"]) ?? "-");
					side.SetTextureLow("-");
					side.OffsetX = (int)AsLong(fl["xoff"], 0);
					if(k > 0) continue;
					foreach(string key in fl.Keys)
						if(key != "a" && key != "b" && key != "mid" && key != "xoff") SetField(side, key, fl[key]);
					SetField(side, "fj_free", (long)i);
					SetField(side, "fj_keys", string.Join(" ", fl.Keys.ToArray()));
				}
				line.SetFlag("twosided", true);
			}
		}

		private static bool Within(List<object> ring, double x, double y)
		{
			bool inside = false;
			for(int i = 0; i < ring.Count; i++)
			{
				List<object> p = (List<object>)ring[i], q = (List<object>)ring[(i + 1) % ring.Count];
				double px = AsDouble(p[0], 0), py = AsDouble(p[1], 0), qx = AsDouble(q[0], 0), qy = AsDouble(q[1], 0);
				if((py > y) != (qy > y) && x < px + (y - py) * (qx - px) / (qy - py)) inside = !inside;
			}
			return inside;
		}

		private static int SectorAt(List<object> rawsectors, double x, double y)
		{
			for(int si = 0; si < rawsectors.Count; si++)
			{
				FjObject s = (FjObject)rawsectors[si];
				if(!Within((List<object>)s["poly"], x, y)) continue;
				bool inhole = false;
				List<object> holes = s["holes"] as List<object>;
				if(holes != null)
					foreach(object h in holes)
					{
						FjObject ho = h as FjObject;
						if(Within((List<object>)(ho != null ? ho["poly"] : h), x, y)) { inhole = true; break; }
					}
				if(!inhole) return si;
			}
			return -1;
		}

		private void ReadThings(MapSet map)
		{
			Dictionary<string, int> types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach(KeyValuePair<int, Config.ThingTypeInfo> t in manager.Config.ThingTypes)
				types[t.Value.Title] = t.Key;
			int unknown = 31000;

			foreach(object o in AsList(root["things"], "\"things\""))
			{
				FjObject raw = AsObject(o, "Each thing");
				string name = AsString(raw["type"]);
				if(name == null) throw new InvalidDataException("A thing has no \"type\".");
				int type;
				if(!types.TryGetValue(name, out type))
				{
					type = unknown++;
					types[name] = type;
					General.ErrorLogger.Add(ErrorType.Warning, "Unknown thing type \"" + name + "\": it is kept as it is.");
				}

				Thing thing = map.CreateThing();
				thing.Update(type, AsDouble(raw["x"], 0), AsDouble(raw["y"], 0), 0.0, (int)AsLong(raw["angle"], 0), 0, 0, 1.0, 1.0,
					new Dictionary<string, bool>(StringComparer.Ordinal), 0, (int)AsLong(raw["tag"], 0), 0, new int[Linedef.NUM_ARGS]);
				foreach(string key in raw.Keys)
					if(key != "type" && key != "x" && key != "y" && key != "angle" && key != "tag") SetField(thing, key, raw[key]);
				SetField(thing, "fj_type", type + " " + name);
				SetField(thing, "fj_keys", string.Join(" ", raw.Keys.ToArray()));
			}
		}

		#endregion

		#region ================== Writing

		public byte[] Serialize(MapSet map)
		{
			return new UTF8Encoding(false).GetBytes(FjJson.Write(Build(map)));
		}

		public override void Write(MapSet map, string mapname, int position)
		{
			byte[] bytes = Serialize(map);
			Lump lump = wad.Insert(LUMP_NAME, position, bytes.Length);
			lump.Stream.Seek(0, SeekOrigin.Begin);
			lump.Stream.Write(bytes, 0, bytes.Length);
		}

		// One edge to be written: where it starts in the file and its attributes.
		private class OutEdge
		{
			public Point Start;   // as written
			public Point End;     // the next point as written
			public FjObject Attrs; // null: none
			public Sidedef Side;
		}

		private FjObject Build(MapSet map)
		{
			FjObject result = new FjObject();
			foreach(string k in root.Keys) result[k] = root[k];
			FjObject defaults = root["defaults"] as FjObject ?? new FjObject();

			// Properties of each sector first: the wall textures depend on the neighbours'.
			Dictionary<Sector, FjObject> own = new Dictionary<Sector, FjObject>();
			Dictionary<Sector, FjObject> merged = new Dictionary<Sector, FjObject>();
			foreach(Sector s in map.Sectors)
			{
				own[s] = WriteSector(s, defaults);
				merged[s] = Merge(defaults, own[s]);
			}

			Dictionary<Sector, List<Sidedef>> sides = map.Sectors.ToDictionary(s => s, s => new List<Sidedef>());
			List<KeyValuePair<int, FjObject>> freelines = new List<KeyValuePair<int, FjObject>>();
			foreach(Linedef line in map.Linedefs)
			{
				if(line.Front == null && line.Back == null) continue;
				if(line.Front != null && line.Back != null && line.Front.Sector == line.Back.Sector)
				{
					freelines.Add(WriteFreeLine(line));
					continue;
				}
				if(line.Front != null) sides[line.Front.Sector].Add(line.Front);
				if(line.Back != null) sides[line.Back.Sector].Add(line.Back);
			}

			List<object> sectors = new List<object>();
			int index = 0;
			foreach(Sector s in map.Sectors)
			{
				WriteLoops(own[s], s, sides[s], merged, index++);
				sectors.Add(own[s]);
			}
			result["sectors"] = sectors;
			result["things"] = WriteThings(map);

			List<object> lines = freelines.Concat(outside).OrderBy(kv => kv.Key).Select(kv => (object)kv.Value).ToList();
			if(lines.Count > 0 || root.Has("lines")) result["lines"] = lines;
			return result;
		}

		private static List<string> KeyList(MapElement element)
		{
			string keys = GetText(element, "fj_keys");
			return keys == null ? null : keys.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
		}

		private static bool IsOwnField(string key)
		{
			return !key.StartsWith("fj_", StringComparison.Ordinal);
		}

		private static FjObject WriteSector(Sector s, FjObject defaults)
		{
			Dictionary<string, object> native = new Dictionary<string, object>();
			native["floor"] = (long)s.FloorHeight;
			native["ceil"] = (long)s.CeilHeight;
			native["floortex"] = s.FloorTexture.ToLowerInvariant();
			native["ceiltex"] = s.CeilTexture.ToLowerInvariant();
			native["light"] = (long)s.Brightness;
			native["tag"] = (long)s.Tag;

			FjObject result = new FjObject();
			List<string> keys = KeyList(s) ?? new List<string>();
			foreach(string key in keys)
			{
				if(key == "poly" || key == "holes") result[key] = null; // filled in later
				else if(native.ContainsKey(key)) result[key] = native[key];
				else if(s.Fields.ContainsKey(key)) result[key] = GetField(s, key);
			}

			// Properties the file did not spell out, written only if they differ from what it would give.
			foreach(string key in new[] { "floor", "ceil", "floortex", "ceiltex", "light", "tag" })
			{
				if(result.Has(key)) continue;
				object fallback = defaults[key];
				if(fallback == null && key == "light") fallback = DEFAULT_LIGHT;
				if(fallback == null && key == "tag") fallback = 0L;
				if(fallback == null || !fallback.Equals(native[key])) result[key] = native[key];
			}

			foreach(KeyValuePair<string, UniValue> f in s.Fields)
				if(IsOwnField(f.Key) && !result.Has(f.Key) && !native.ContainsKey(f.Key)) result[f.Key] = GetField(s, f.Key);
			return result;
		}

		private static Point VertexPoint(Vertex v)
		{
			return new Point((int)Math.Round(v.Position.x), (int)Math.Round(v.Position.y));
		}

		// The sector's sides run with the sector on their right.
		private static Point SideStart(Sidedef s) { return VertexPoint(s.IsFront ? s.Line.Start : s.Line.End); }
		private static Point SideEnd(Sidedef s) { return VertexPoint(s.IsFront ? s.Line.End : s.Line.Start); }

		// Follows the sides around into closed loops. At a point where more than two
		// meet, takes the sharpest turn to the right, which keeps each loop simple.
		private static List<List<Sidedef>> TraceLoops(List<Sidedef> sides, int sectorindex)
		{
			Dictionary<Point, List<Sidedef>> from = new Dictionary<Point, List<Sidedef>>();
			foreach(Sidedef s in sides)
			{
				List<Sidedef> list;
				if(!from.TryGetValue(SideStart(s), out list)) from[SideStart(s)] = list = new List<Sidedef>();
				list.Add(s);
			}

			HashSet<Sidedef> used = new HashSet<Sidedef>();
			List<List<Sidedef>> loops = new List<List<Sidedef>>();
			foreach(Sidedef first in sides)
			{
				if(used.Contains(first)) continue;
				List<Sidedef> loop = new List<Sidedef>();
				Sidedef side = first;
				while(true)
				{
					loop.Add(side);
					used.Add(side);
					Point a = SideStart(side), b = SideEnd(side);
					List<Sidedef> next;
					Sidedef best = null;
					double bestturn = double.MaxValue;
					string via = GetText(side, "fj_via");
					if(via != null && from.TryGetValue(b, out next))
						best = next.FirstOrDefault(n => !used.Contains(n) && SideEnd(n).ToString() == via);
					if(best == null && b.Equals(SideStart(first))) break;
					if(best == null && from.TryGetValue(b, out next))
						foreach(Sidedef n in next)
						{
							if(used.Contains(n)) continue;
							Point c = SideEnd(n);
							double back = Math.Atan2(a.Y - b.Y, a.X - b.X);
							double turn = Math.Atan2(c.Y - b.Y, c.X - b.X) - back;
							while(turn <= 0) turn += Math.PI * 2;
							if(turn < bestturn) { bestturn = turn; best = n; }
						}
					if(best == null)
						throw new InvalidDataException("Sector " + sectorindex + " is not closed at (" + b + ").");
					side = best;
				}
				if(loop.Count < 3) throw new InvalidDataException("Sector " + sectorindex + " has a polygon with fewer than 3 sides.");
				loops.Add(loop);
			}
			return loops;
		}

		private static long Area(List<Sidedef> loop)
		{
			long area = 0;
			foreach(Sidedef s in loop)
			{
				Point a = SideStart(s), b = SideEnd(s);
				area += (long)a.X * b.Y - (long)b.X * a.Y;
			}
			return area;
		}

		private void WriteLoops(FjObject target, Sector sector, List<Sidedef> sides, Dictionary<Sector, FjObject> merged, int index)
		{
			if(sides.Count == 0) throw new InvalidDataException("Sector " + index + " has no sides.");
			List<List<Sidedef>> traced = TraceLoops(sides, index);

			// Outer boundaries turn clockwise (negative area), holes the other way.
			int outers = traced.Count(l => Area(l) < 0);
			if(outers != 1)
				throw new InvalidDataException("Sector " + index + " is made of " + outers + " separate areas. Each area must be a sector of its own.");

			List<KeyValuePair<int, object>> loops = new List<KeyValuePair<int, object>>();
			foreach(List<Sidedef> loop in traced)
			{
				bool hole = Area(loop) > 0;
				int order = int.MaxValue;
				Sidedef anchor = null;
				bool reversed = false;
				string holewall = null;
				foreach(Sidedef s in loop)
				{
					string mark = GetText(s, "fj_loop");
					if(mark == null) continue;
					int colon = mark.IndexOf(':');
					int o = int.Parse(mark.Substring(0, colon));
					if((o > 0) != hole || o >= order) continue;
					order = o;
					anchor = s;
					reversed = s.Fields.ContainsKey("fj_rev");
					holewall = GetText(s, "fj_holewall");
				}
				if(!hole) order = -1;

				List<Sidedef> run = new List<Sidedef>(loop);
				if(reversed) run.Reverse();
				List<OutEdge> edges = new List<OutEdge>();
				foreach(Sidedef s in run)
				{
					OutEdge e = new OutEdge();
					e.Side = s;
					e.Start = reversed ? SideEnd(s) : SideStart(s);
					e.End = reversed ? SideStart(s) : SideEnd(s);
					e.Attrs = WriteSide(s, holewall, merged);
					edges.Add(e);
				}
				MergeSplits(edges);
				foreach(OutEdge e in edges) PlaceAlong(e, reversed);

				int start = Math.Max(0, edges.FindIndex(e => e.Side == anchor));
				List<object> points = new List<object>();
				for(int i = 0; i < edges.Count; i++)
				{
					OutEdge e = edges[(start + i) % edges.Count];
					List<object> p = new List<object> { (long)e.Start.X, (long)e.Start.Y };
					if(e.Attrs != null) p.Add(e.Attrs);
					points.Add(p);
				}

				object value = points;
				if(holewall != null)
				{
					FjObject h = new FjObject();
					h["poly"] = points;
					h["wall"] = holewall;
					value = h;
				}
				loops.Add(new KeyValuePair<int, object>(order, value));
			}

			loops = loops.OrderBy(kv => kv.Key).ToList();
			target["poly"] = loops[0].Value;
			if(loops.Count > 1) target["holes"] = loops.Skip(1).Select(kv => kv.Value).ToList();
			else if(target.Has("holes")) target.Remove("holes");
		}

		private static FjObject WriteSide(Sidedef side, string holewall, Dictionary<Sector, FjObject> merged)
		{
			Linedef line = side.Line;
			Sidedef other = side.Other;
			FjObject own = merged[side.Sector];
			FjObject neighbour = other == null ? null : merged[other.Sector];
			FjObject named = GetField(side, "fj_tex") as FjObject ?? new FjObject();
			bool illusory = other != null && (side.Fields.ContainsKey("illusory") || other.Fields.ContainsKey("illusory"));

			Dictionary<string, object> values = new Dictionary<string, object>();

			// Textures: keep what the file said if it still gives what the side shows,
			// otherwise name the texture only where it differs from the inherited one.
			string[] now = { Name(side.HighTexture), Name(side.MiddleTexture), Name(side.LowTexture) };
			string[] written = Resolve(named, holewall, own, neighbour, illusory);
			string[] inherited = Resolve(null, holewall, own, neighbour, illusory);
			string[] keys = neighbour == null ? new[] { null, "tex", null }
				: new[] { "upper", illusory ? "tex" : "mid", "lower" };
			foreach(string key in named.Keys) values[key] = named[key];
			for(int i = 0; i < 3; i++)
			{
				if(keys[i] == null || now[i] == written[i]) continue;
				if(now[i] == inherited[i] || now[i] == "-") values.Remove(keys[i]);
				else values[keys[i]] = now[i];
			}

			if(side.OffsetX != 0) values["xoff"] = (long)side.OffsetX;
			if(side.OffsetY != 0) values["yoff"] = (long)side.OffsetY;

			foreach(KeyValuePair<string, UniValue> f in side.Fields)
				if(IsOwnField(f.Key)) values[f.Key] = GetField(side, f.Key);

			// Unpegged flags set or cleared on the line.
			bool door = other == null && AsString(own["type"]) == "door";
			WriteUnpeg(values, side, "unpeg_upper", line.IsFlagSet("dontpegtop"), false);
			WriteUnpeg(values, side, "unpeg_lower", line.IsFlagSet("dontpegbottom"), door);

			List<string> order = KeyList(side);
			if(order != null)
			{
				if(order.Contains("xoff") && !values.ContainsKey("xoff")) values["xoff"] = 0L;
				if(order.Contains("yoff") && !values.ContainsKey("yoff")) values["yoff"] = 0L;
			}

			FjObject result = new FjObject();
			if(order != null)
				foreach(string key in order)
					if(values.ContainsKey(key)) result[key] = values[key];
			foreach(KeyValuePair<string, object> kv in values)
				if(!result.Has(kv.Key)) result[kv.Key] = kv.Value;

			return result.Count > 0 || order != null ? result : null;
		}

		private static void WriteUnpeg(Dictionary<string, object> values, Sidedef side, string key, bool flag, bool implied)
		{
			Sidedef other = side.Other;
			bool mine = values.ContainsKey(key) && values[key] is bool && (bool)values[key];
			bool theirs = other != null && other.Fields.ContainsKey(key) && true.Equals(other.Fields[key].Value);
			if(flag == (mine || theirs || implied)) return;
			if(!flag) values.Remove(key);
			else if(side.IsFront) values[key] = true;
		}

		private static string Name(string texture)
		{
			return string.IsNullOrEmpty(texture) || texture == "-" ? "-" : texture.ToLowerInvariant();
		}

		// Puts back together the pieces an edge was cut into on reading.
		private static void MergeSplits(List<OutEdge> edges)
		{
			for(int i = edges.Count - 1; i >= 0 && edges.Count > 3; i--)
			{
				OutEdge e = edges[i % edges.Count];
				OutEdge prev = edges[(i - 1 + edges.Count) % edges.Count];
				if(GetText(e.Side, "fj_split") != e.Start.ToString()) continue;
				long ax = prev.End.X - prev.Start.X, ay = prev.End.Y - prev.Start.Y;
				long bx = e.End.X - e.Start.X, by = e.End.Y - e.Start.Y;
				if(!prev.End.Equals(e.Start) || ax * by - ay * bx != 0 || ax * bx + ay * by <= 0) continue;
				if(FjJson.Write(prev.Attrs) != FjJson.Write(e.Attrs)) continue;
				prev.End = e.End;
				edges.RemoveAt(i % edges.Count);
			}
		}

		// Decals and switches sit at a distance "x" along an edge. When the edge is no
		// longer the one they were read with (split, joined or stretched), works out
		// which of them are on this one, and where.
		private static void PlaceAlong(OutEdge e, bool reversed)
		{
			if(e.Attrs == null) return;
			string mark = GetText(e.Side, "fj_edge");
			if(mark == null) return;
			string[] n = mark.Split(',');
			Point from = new Point(int.Parse(n[0]), int.Parse(n[1])), to = new Point(int.Parse(n[2]), int.Parse(n[3]));
			Point a = reversed ? e.End : e.Start, b = reversed ? e.Start : e.End;
			if(a.Equals(from) && b.Equals(to)) return;

			double ox = to.X - from.X, oy = to.Y - from.Y, olength = Math.Sqrt(ox * ox + oy * oy);
			double nx = b.X - a.X, ny = b.Y - a.Y, nlength = Math.Sqrt(nx * nx + ny * ny);
			if(olength == 0 || nlength == 0) return;
			bool collinear = Math.Abs(ox * (a.Y - from.Y) - oy * (a.X - from.X)) < 0.5
				&& Math.Abs(ox * (b.Y - from.Y) - oy * (b.X - from.X)) < 0.5 && ox * nx + oy * ny > 0;

			Func<object, double?> move = delegate(object x)
			{
				double old = x == null ? olength / 2 : AsDouble(x, olength / 2);
				if(!collinear) return old * nlength / olength;
				double wx = from.X + ox / olength * old, wy = from.Y + oy / olength * old;
				double local = ((wx - a.X) * nx + (wy - a.Y) * ny) / nlength;
				bool atend = b.Equals(to); // nothing follows: the end is this piece's too
				return local >= -0.001 && (local < nlength - 0.001 || (atend && local < nlength + 0.001)) ? local : (double?)null;
			};

			object decals = e.Attrs["decals"];
			if(decals != null)
			{
				List<object> list = decals as List<object> ?? new List<object> { decals };
				List<object> kept = new List<object>();
				foreach(object o in list)
				{
					FjObject d = o as FjObject;
					if(d == null) continue;
					double? x = move(d["x"]);
					if(x == null) continue;
					FjObject copy = new FjObject();
					foreach(string k in d.Keys) copy[k] = d[k];
					copy["x"] = Units(x.Value, nlength);
					kept.Add(copy);
				}
				if(kept.Count == 0) e.Attrs.Remove("decals");
				else e.Attrs["decals"] = kept.Count == 1 ? kept[0] : kept;
			}

			if(e.Attrs.Has("switch") || e.Attrs.Has("button"))
			{
				double? x = move(e.Attrs["x"]);
				if(x == null)
					foreach(string k in new[] { "switch", "button", "x", "z", "decal", "action", "lock" }) e.Attrs.Remove(k);
				else
					e.Attrs["x"] = Units(x.Value, nlength);
			}
		}

		private static long Units(double x, double length)
		{
			return (long)Math.Max(0, Math.Min(Math.Round(x), Math.Floor(length)));
		}

		private static KeyValuePair<int, FjObject> WriteFreeLine(Linedef line)
		{
			Sidedef side = line.Front.Fields.ContainsKey("fj_free") || !line.Back.Fields.ContainsKey("fj_free") ? line.Front : line.Back;
			Dictionary<string, object> values = new Dictionary<string, object>();
			Point a = VertexPoint(line.Start), b = VertexPoint(line.End);
			values["a"] = new List<object> { (long)a.X, (long)a.Y };
			values["b"] = new List<object> { (long)b.X, (long)b.Y };
			if(Name(side.MiddleTexture) != "-") values["mid"] = Name(side.MiddleTexture);
			if(side.OffsetX != 0) values["xoff"] = (long)side.OffsetX;
			foreach(KeyValuePair<string, UniValue> f in side.Fields)
				if(IsOwnField(f.Key)) values[f.Key] = GetField(side, f.Key);

			FjObject result = new FjObject();
			List<string> order = KeyList(side);
			if(order != null)
			{
				if(order.Contains("xoff") && !values.ContainsKey("xoff")) values["xoff"] = 0L;
				foreach(string key in order)
					if(values.ContainsKey(key)) result[key] = values[key];
			}
			foreach(KeyValuePair<string, object> kv in values)
				if(!result.Has(kv.Key)) result[kv.Key] = kv.Value;

			UniValue at;
			int index = side.Fields.TryGetValue("fj_free", out at) && at.Value is int ? (int)at.Value : int.MaxValue;
			return new KeyValuePair<int, FjObject>(index, result);
		}

		private List<object> WriteThings(MapSet map)
		{
			Dictionary<int, string> names = new Dictionary<int, string>();
			foreach(KeyValuePair<int, Config.ThingTypeInfo> t in manager.Config.ThingTypes)
				names[t.Key] = t.Value.Title;
			foreach(Thing t in map.Things)
			{
				// Types the configuration does not know keep the name they came with.
				string mark = GetText(t, "fj_type");
				if(mark == null) continue;
				int space = mark.IndexOf(' ');
				int type = int.Parse(mark.Substring(0, space));
				if(!names.ContainsKey(type)) names[type] = mark.Substring(space + 1);
			}

			List<object> result = new List<object>();
			foreach(Thing t in map.Things)
			{
				string name;
				if(!names.TryGetValue(t.Type, out name))
					throw new InvalidDataException("A thing at (" + t.Position.x + "," + t.Position.y + ") has a type this game does not have.");

				Dictionary<string, object> values = new Dictionary<string, object>();
				values["type"] = name;
				values["x"] = (long)Math.Round(t.Position.x);
				values["y"] = (long)Math.Round(t.Position.y);
				List<string> order = KeyList(t);
				int angle = t.AngleDoom;
				if(order != null && order.Contains("angle"))
				{
					// The file may say -90 where UDB says 270.
					values["angle"] = (long)angle;
				}
				else if(angle != 0) values["angle"] = (long)angle;
				if(t.Tag != 0 || (order != null && order.Contains("tag"))) values["tag"] = (long)t.Tag;
				foreach(KeyValuePair<string, UniValue> f in t.Fields)
					if(IsOwnField(f.Key)) values[f.Key] = GetField(t, f.Key);

				FjObject thing = new FjObject();
				if(order != null)
					foreach(string key in order)
						if(values.ContainsKey(key)) thing[key] = values[key];
				foreach(KeyValuePair<string, object> kv in values)
					if(!thing.Has(kv.Key)) thing[kv.Key] = kv.Value;
				result.Add(thing);
			}
			return result;
		}

		#endregion
	}
}
