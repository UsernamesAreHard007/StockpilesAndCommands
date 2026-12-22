using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace StockpilesAndCommands
{
    /// <summary>
    /// The two limit drop-downs on the Industry tab. Aurora refreshes the tab through one 20-control method (i7.k); a postfix
    /// on it builds each drop-down once, right next to its row's Start/Stop button, then just re-points it at the colony
    /// being displayed on every refresh:
    ///
    ///   "Fuel Limit"  left of the Fuel Refinery button (cmdRefinery,    param 13)  - amounts in litres, Aurora style: 250m, 1.5b
    ///   "MSP Limit"   left of the Maintenance button   (cmdMaintenance, param 14)  - plain numbers: 50000, 50k, 1.5m
    /// </summary>
    internal static class IndustryUi
    {
        internal static bool Enabled;

        private const string StyleReferenceComboName = "cboTargetSpecies"; // the Genetic Modification drop-down

        private static readonly LimitBox FuelBox = new LimitBox
        {
            Kind = Resource.Fuel,
            ButtonName = "cmdRefinery",
            LabelName = "lblRefineries",
            BoxName = "cboFuelLimit",
            CaptionName = "lblFuelLimit",
            Caption = "Fuel Limit",
            MaxValue = 1000000000000m,
            Presets = new[] { "No limit", "1m", "5m", "10m", "25m", "50m", "100m", "250m", "500m", "1b", "2.5b" },
            Format = FormatLitres,
            Help = "Maximum fuel stockpile for this colony, in litres. At the limit the refinery stops (no Sorium used), " +
                   "and the \"Transfer Fuel to Colony (...)\" limit orders won't unload above it. " +
                   "The \"Refuel from Colony Until Full (Keep Limit)\" order leaves this much in the stockpile.\n" +
                   "Pick a preset or type an amount (250m, 1.5b, 500000). \"No limit\" = vanilla behaviour."
        };

        private static readonly LimitBox MspBox = new LimitBox
        {
            Kind = Resource.Msp,
            ButtonName = "cmdMaintenance",
            LabelName = "lblMaintenance",
            BoxName = "cboMspLimit",
            CaptionName = "lblMspLimit",
            Caption = "MSP Limit",
            MaxValue = 1000000000m,
            Presets = new[] { "No limit", "10,000", "25,000", "50,000", "100,000", "250,000", "500,000", "1,000,000", "2,500,000", "5,000,000" },
            Format = FormatMsp,
            Help = "Maximum MSP stockpile for this colony. At the limit it stops producing MSP (no minerals or wealth used), " +
                   "and the \"Transfer Maint Supplies to Colony (...)\" limit orders won't unload above it.\n" +
                   "Pick a preset or type a number (50000, 50k, 1.5m). \"No limit\" = vanilla behaviour."
        };

        /// <summary>
        /// Postfix on i7.k(...): "__instance" is the colony being displayed, "__13" the refinery Start/Stop button and "__14"
        /// the maintenance Start/Stop button (each one's parent panel is its row).
        /// </summary>
        public static void RefreshPostfix(global::i7 __instance, Button __13, Button __14)
        {
            try
            {
                if (!Enabled || __instance == null) return;
                FuelBox.Update(__instance, __13);
                MspBox.Update(__instance, __14);
            }
            catch (Exception e)
            {
                Log.Once("Industry-tab drop-down error: " + e);
            }
        }

        // ------------------------------------------------------------------ formatting / parsing

        /// <summary>Aurora-style compact litres: 272.9m, 1.68b, 500k; "No limit" for 0.</summary>
        internal static string FormatLitres(decimal litres)
        {
            if (litres <= 0m) return "No limit";
            if (litres >= 1000000000m) return (litres / 1000000000m).ToString("0.###", CultureInfo.InvariantCulture) + "b";
            if (litres >= 1000000m) return (litres / 1000000m).ToString("0.###", CultureInfo.InvariantCulture) + "m";
            if (litres >= 1000m) return (litres / 1000m).ToString("0.###", CultureInfo.InvariantCulture) + "k";
            return litres.ToString("0", CultureInfo.InvariantCulture);
        }

        internal static string FormatMsp(decimal msp)
        {
            return msp <= 0m ? "No limit" : msp.ToString("N0", CultureInfo.InvariantCulture);
        }

        /// <summary>Accepts "250m", "1.5b", "500k", "500000", "500,000", "no limit", "0", "" (the last three = no limit).</summary>
        internal static bool TryParseLimit(string text, decimal max, out decimal value)
        {
            value = 0m;
            if (text == null) return false;

            string cleaned = text.Trim().Replace(",", "").Replace(" ", "").ToLowerInvariant();
            if (cleaned.Length == 0 || cleaned == "nolimit" || cleaned == "none" || cleaned == "off") return true;

            decimal multiplier = 1m;
            if (cleaned.EndsWith("k")) { multiplier = 1000m; cleaned = cleaned.Substring(0, cleaned.Length - 1); }
            else if (cleaned.EndsWith("m")) { multiplier = 1000000m; cleaned = cleaned.Substring(0, cleaned.Length - 1); }
            else if (cleaned.EndsWith("b")) { multiplier = 1000000000m; cleaned = cleaned.Substring(0, cleaned.Length - 1); }

            decimal parsed;
            if (!decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)) return false;

            parsed *= multiplier;
            if (parsed < 0m || parsed > max) return false;

            value = Math.Round(parsed, 0);
            return true;
        }

        // ------------------------------------------------------------------ one drop-down

        private sealed class LimitBox
        {
            public Resource Kind;
            public string ButtonName, LabelName, BoxName, CaptionName, Caption, Help;
            public decimal MaxValue;
            public string[] Presets;
            public Func<decimal, string> Format;

            private ComboBox _box;
            private string _shownText;

            public void Update(global::i7 colony, Button anchorButton)
            {
                if (anchorButton == null || anchorButton.Name != ButtonName) return;

                Control row = anchorButton.Parent;
                if (row == null) return;

                if (_box == null || _box.IsDisposed || _box.Parent != row) _box = Build(row, anchorButton);

                _box.Tag = colony;
                if (!_box.Focused && !_box.DroppedDown) Show(LimitStore.Get(Kind, colony.aw));
            }

            private ComboBox Build(Control row, Button anchorButton)
            {
                Control labelReference = Find(row, LabelName, false);
                Form form = row.FindForm();
                Control styleReference = form != null ? Find(form, StyleReferenceComboName, true) : null;

                ComboBox box = new ComboBox();
                box.Name = BoxName;
                box.DropDownStyle = ComboBoxStyle.DropDown; // editable: pick a preset or type any number
                box.Width = 96;
                box.MaxLength = 12;
                foreach (string preset in Presets) box.Items.Add(preset);

                ComboBox styleCombo = styleReference as ComboBox;
                if (styleCombo != null)
                {
                    box.FlatStyle = styleCombo.FlatStyle;
                    box.BackColor = styleCombo.BackColor;
                    box.ForeColor = styleCombo.ForeColor;
                    box.Font = styleCombo.Font;
                }
                else if (labelReference != null)
                {
                    box.Font = labelReference.Font;
                }

                box.Left = anchorButton.Left - box.Width - 10;
                box.Top = anchorButton.Top + (anchorButton.Height - box.Height) / 2;
                box.Anchor = anchorButton.Anchor;

                System.Windows.Forms.Label caption = new System.Windows.Forms.Label();
                caption.Name = CaptionName;
                caption.Text = Caption;
                caption.AutoSize = true;
                caption.BackColor = Color.Transparent;
                if (labelReference != null)
                {
                    caption.Font = labelReference.Font;
                    caption.ForeColor = labelReference.ForeColor;
                }
                Size captionSize = caption.GetPreferredSize(Size.Empty);
                caption.Left = box.Left - captionSize.Width - 6;
                caption.Top = box.Top + (box.Height - captionSize.Height) / 2;
                caption.Anchor = anchorButton.Anchor;

                ToolTip tip = new ToolTip();
                tip.SetToolTip(box, Help);
                tip.SetToolTip(caption, Help);

                box.SelectionChangeCommitted += delegate (object sender, EventArgs args)
                {
                    ComboBox source = (ComboBox)sender;
                    Commit(source, source.SelectedItem as string);
                };
                box.KeyDown += delegate (object sender, KeyEventArgs args)
                {
                    if (args.KeyCode != Keys.Enter) return;
                    args.SuppressKeyPress = true;
                    ComboBox source = (ComboBox)sender;
                    Commit(source, source.Text);
                };
                box.Leave += delegate (object sender, EventArgs args)
                {
                    ComboBox source = (ComboBox)sender;
                    Commit(source, source.Text);
                };

                row.Controls.Add(caption);
                row.Controls.Add(box);
                caption.BringToFront();
                box.BringToFront();
                return box;
            }

            private void Commit(ComboBox box, string text)
            {
                try
                {
                    global::i7 colony = box.Tag as global::i7;
                    if (colony == null) return;

                    // Untouched box (user only focused and left it): do not re-save the rounded display text.
                    if (text == _shownText) return;

                    decimal value;
                    if (TryParseLimit(text, MaxValue, out value)) LimitStore.Set(Kind, colony.aw, value);

                    // Show what is actually stored (also reverts text that could not be parsed).
                    Show(LimitStore.Get(Kind, colony.aw));
                }
                catch (Exception e)
                {
                    Log.Once("Limit drop-down commit error: " + e);
                }
            }

            private void Show(decimal limit)
            {
                string text = Format(limit);
                _shownText = text;
                if (_box != null && _box.Text != text) _box.Text = text;
            }

            private static Control Find(Control root, string name, bool searchAllChildren)
            {
                Control[] matches = root.Controls.Find(name, searchAllChildren);
                return matches.Length > 0 ? matches[0] : null;
            }
        }
    }
}
