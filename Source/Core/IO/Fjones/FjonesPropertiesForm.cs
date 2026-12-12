// What a level says about itself, outside its sectors and things.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace CodeImp.DoomBuilder.IO
{
	internal sealed class FjonesPropertiesForm : Form
	{
		private readonly FjObject root;
		private readonly TextBox[] boxes;

		// key, label, inside "defaults"
		private static readonly string[][] ROWS =
		{
			new[] { "name", "Level name", "" },
			new[] { "sky", "Sky texture", "" },
			new[] { "wall", "Default wall", "d" },
			new[] { "floortex", "Default floor", "d" },
			new[] { "ceiltex", "Default ceiling", "d" },
			new[] { "light", "Default light", "d" },
		};

		private FjonesPropertiesForm(FjObject root)
		{
			this.root = root;
			Text = "Level properties";
			FormBorderStyle = FormBorderStyle.FixedDialog;
			MaximizeBox = false;
			MinimizeBox = false;
			ShowInTaskbar = false;
			StartPosition = FormStartPosition.CenterParent;
			AutoScaleMode = AutoScaleMode.Font;
			AutoSize = true;
			AutoSizeMode = AutoSizeMode.GrowAndShrink;

			TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(10) };
			boxes = new TextBox[ROWS.Length];
			FjObject defaults = root["defaults"] as FjObject ?? new FjObject();
			for(int i = 0; i < ROWS.Length; i++)
			{
				object value = (ROWS[i][2] == "d" ? defaults : root)[ROWS[i][0]];
				table.Controls.Add(new Label { Text = ROWS[i][1], AutoSize = true, Anchor = AnchorStyles.Left }, 0, i);
				boxes[i] = new TextBox { Width = 220, Text = value == null ? "" : value.ToString() };
				table.Controls.Add(boxes[i], 1, i);
			}

			Button ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
			Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
			FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right };
			buttons.Controls.Add(cancel);
			buttons.Controls.Add(ok);
			table.Controls.Add(buttons, 1, ROWS.Length);
			Controls.Add(table);
			AcceptButton = ok;
			CancelButton = cancel;
		}

		// The game's fonts are Latin-1 and the name has 31 bytes of UTF-8 to fit in.
		private static string CheckName(string name)
		{
			foreach(char c in name)
				if(c < 0x20 || c > 0xFF) return "The level name may only use Latin-1 characters.";
			return Encoding.UTF8.GetByteCount(name) > 31 ? "The level name is too long (31 bytes at most)." : null;
		}

		private bool Apply()
		{
			string problem = CheckName(boxes[0].Text);
			int light = 0;
			if(problem == null && boxes[5].Text.Length > 0 && (!int.TryParse(boxes[5].Text, out light) || light < 0 || light > 255))
				problem = "The light is a number from 0 to 255.";
			if(problem != null)
			{
				MessageBox.Show(this, problem, Text);
				return false;
			}

			bool changed = false;
			FjObject defaults = root["defaults"] as FjObject ?? new FjObject();
			for(int i = 0; i < ROWS.Length; i++)
			{
				FjObject target = ROWS[i][2] == "d" ? defaults : root;
				string key = ROWS[i][0], text = boxes[i].Text;
				object value = key == "light" && text.Length > 0 ? (object)(long)light : text;
				if(text.Length == 0)
				{
					if(target.Has(key)) { target.Remove(key); changed = true; }
				}
				else if(!value.Equals(target[key]))
				{
					target[key] = value;
					changed = true;
				}
			}
			if(!root.Has("defaults") && defaults.Count > 0) root["defaults"] = defaults;
			return changed;
		}

		public static void Edit(IWin32Window owner)
		{
			FjonesMapSetIO io = General.Map == null ? null : General.Map.FormatInterface as FjonesMapSetIO;
			if(io == null) return;
			using(FjonesPropertiesForm form = new FjonesPropertiesForm(io.Root))
			{
				while(form.ShowDialog(owner) == DialogResult.OK)
				{
					if(CheckName(form.boxes[0].Text) != null) { form.Apply(); continue; }
					if(form.Apply()) General.Map.IsChanged = true;
					break;
				}
			}
		}
	}
}
