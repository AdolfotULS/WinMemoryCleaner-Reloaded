using System.Drawing;
using System.Windows.Forms;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Tray Icon Context Menu Control
    /// </summary>
    /// <seealso cref="ContextMenuStrip" />
    public sealed class TrayIconContextMenuControl : ContextMenuStrip
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="TrayIconContextMenuControl" /> class.
        /// </summary>
        public TrayIconContextMenuControl()
        {
            Padding = new Padding(4);
            Renderer = new ToolStripRenderer();
            ShowCheckMargin = false;
            ShowImageMargin = false;

            // Rounded border
            var windowCornerPreference = Constants.Windows.DesktopWindowManager.Value.WindowCornerPreferenceRound;
            SetWindowAttribute(Constants.Windows.DesktopWindowManager.Attribute.WindowCornerPreference, windowCornerPreference);

            ApplyTheme();
        }

        /// <summary>
        /// Re-reads the theme colors and applies them to the menu and its DWM border. Call after the theme changes.
        /// </summary>
        public void ApplyTheme()
        {
            BackColor = ThemeManager.PrimaryBackgroundColor;
            ForeColor = ThemeManager.SecondaryForegroundColor;

            // Border color
            var borderColor = ColorTranslator.ToWin32(GetBorderColor());
            SetWindowAttribute(Constants.Windows.DesktopWindowManager.Attribute.BorderColor, borderColor);

            Invalidate(true);
        }

        /// <summary>
        /// Sets a DWM window attribute on the menu window.
        /// </summary>
        /// <param name="attribute">The attribute</param>
        /// <param name="value">The value</param>
        /// <returns><c>true</c> if the attribute was applied; <c>false</c> if it is not supported (e.g. before Windows 11)</returns>
        private bool SetWindowAttribute(int attribute, int value)
        {
            return NativeMethods.DwmSetWindowAttribute(Handle, attribute, ref value, sizeof(int)) == 0;
        }

        /// <summary>
        /// Gets the border color matching the main window theme.
        /// </summary>
        /// <returns>Border color for consistency with main window</returns>
        private static Color GetBorderColor()
        {
            return ThemeManager.SecondaryBackgroundColor;
        }

        /// <summary>
        /// Tool Strip Renderer
        /// </summary>
        /// <seealso cref="ToolStripProfessionalRenderer" />
        public class ToolStripRenderer : ToolStripProfessionalRenderer
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="ToolStripRenderer" /> class.
            /// </summary>
            public ToolStripRenderer()
                : base(new ToolStripColorTable())
            {
                RoundedEdges = true;
            }

            /// <summary>
            /// </summary>
            /// <param name="e">A <see cref="T:System.Windows.Forms.ToolStripItemTextRenderEventArgs" /> that contains the event data.</param>
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                base.OnRenderItemText(e);

                e.Item.ForeColor = e.Item.Selected ? ThemeManager.AccentColor : ThemeManager.SecondaryForegroundColor;
            }

            /// <summary>
            /// </summary>
            /// <param name="e">A <see cref="T:System.Windows.Forms.ToolStripItemRenderEventArgs" /> that contains the event data.</param>
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
            }

            /// <summary>
            /// </summary>
            /// <param name="e">A <see cref="T:System.Windows.Forms.ToolStripSeparatorRenderEventArgs" /> that contains the event data.</param>
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                var toolStripSeparator = e.Item as ToolStripSeparator;

                if (toolStripSeparator == null)
                {
                    base.OnRenderSeparator(e);
                    return;
                }

                using var pen = new Pen(GetBorderColor(), 2);
                var y = toolStripSeparator.Height / 2;
                e.Graphics.DrawLine(pen, 0, y, toolStripSeparator.Width, y);
            }

            /// <summary>
            /// ToolStrip Color Table
            /// </summary>
            /// <seealso cref="ProfessionalColorTable" />
            public class ToolStripColorTable : ProfessionalColorTable
            {
                /// <summary>
                /// Gets the color that is the border color to use on a <see cref="T:System.Windows.Forms.MenuStrip" />.
                /// </summary>
                public override Color MenuBorder
                {
                    get { return GetBorderColor(); }
                }

                /// <summary>
                /// Gets the starting color of the gradient used when a top-level ToolStripMenuItem is pressed down.
                /// </summary>
                public override Color MenuItemPressedGradientBegin
                {
                    get { return Color.Transparent; }
                }

                /// <summary>
                /// Gets the end color of the gradient used when a top-level ToolStripMenuItem is pressed down.
                /// </summary>
                public override Color MenuItemPressedGradientEnd
                {
                    get { return Color.Transparent; }
                }

                /// <summary>
                /// Gets the solid color to use when the menu item is selected.
                /// </summary>
                public override Color MenuItemSelected
                {
                    get { return Color.Transparent; }
                }

                /// <summary>
                /// Gets the starting color of the gradient used when the ToolStripMenuItem is selected.
                /// </summary>
                public override Color MenuItemSelectedGradientBegin
                {
                    get { return Color.Transparent; }
                }

                /// <summary>
                /// Gets the end color of the gradient used when the ToolStripMenuItem is selected.
                /// </summary>
                public override Color MenuItemSelectedGradientEnd
                {
                    get { return Color.Transparent; }
                }
            }
        }
    }
}