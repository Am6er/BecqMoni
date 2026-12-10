/*
 * Copyright © 2005, Mathew Hall
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without modification, 
 * are permitted provided that the following conditions are met:
 *
 *    - Redistributions of source code must retain the above copyright notice, 
 *      this list of conditions and the following disclaimer.
 * 
 *    - Redistributions in binary form must reproduce the above copyright notice, 
 *      this list of conditions and the following disclaimer in the documentation 
 *      and/or other materials provided with the distribution.
 *
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND 
 * ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED 
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. 
 * IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, 
 * INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT 
 * NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, 
 * OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, 
 * WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) 
 * ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY 
 * OF SUCH DAMAGE.
 */


using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;


namespace XPTable.Models
{
    /// <summary>
    /// A specialized ContextMenu for Column Headers
    /// </summary>
    [ToolboxItem(false)]
    public class HeaderContextMenu : ContextMenu
    {
        #region Class Data

        /// <summary>
        /// Specifies whether the menu is enabled
        /// </summary>
        private bool enabled;

        /// <summary>
        /// More columns menuitem
        /// </summary>
        private MenuItem moreMenuItem;

        /// <summary>
        /// Seperator menuitem
        /// </summary>
        private MenuItem separator;
        private readonly List<MenuItem> columnItems = new List<MenuItem>();

        #endregion


        #region Constructor

        /// <summary>
        /// Initializes a new instance of the HeaderContextMenu class with 
        /// no menu items specified
        /// </summary>
        public HeaderContextMenu() : base()
        {
            this.enabled = true;

            this.moreMenuItem = new MenuItem("More...", new EventHandler(moreMenuItem_Click));
            this.separator = new MenuItem("-");
        }

        #endregion


        #region Methods

        /// <summary>
        /// Displays the shortcut menu at the specified position
        /// </summary>
        /// <param name="control">A Control object that specifies the control 
        /// with which this shortcut menu is associated</param>
        /// <param name="pos">A Point object that specifies the coordinates at 
        /// which to display the menu. These coordinates are specified relative 
        /// to the client coordinates of the control specified in the control 
        /// parameter</param>
        public new void Show(Control control, Point pos)
        {
            if (control == null)
            {
                throw new ArgumentNullException("control", "control cannot be null");
            }

            if (!(control is Table))
            {
                throw new ArgumentException("control must be of type Table", "control");
            }

            if (((Table)control).ColumnModel == null)
            {
                throw new InvalidOperationException("The specified Table does not have an associated ColumnModel");
            }

            base.Show(control, pos);
        }


        /// <summary>
        /// 
        /// </summary>
        internal bool Enabled
        {
            get
            {
                return this.enabled;
            }

            set
            {
                this.enabled = value;
            }
        }

        #endregion


        #region Events

        /// <summary>
        /// Raises the Popup event
        /// </summary>
        /// <param name="e">An EventArgs that contains the event data</param>
        protected override void OnPopup(EventArgs e)
        {
            foreach (MenuItem item in this.columnItems)
            {
                if (item.Parent == this)
                    this.MenuItems.Remove(item);
                item.Dispose();
            }

            this.columnItems.Clear();
            if (this.separator.Parent == this)
                this.MenuItems.Remove(this.separator);
            if (this.moreMenuItem.Parent == this)
                this.MenuItems.Remove(this.moreMenuItem);

            ColumnModel model = (this.SourceControl as Table)?.ColumnModel;
            if (model != null)
            {
                for (int i = 0; i < model.Columns.Count; i++)
                {
                    if (i == 10)
                    {
                        this.MenuItems.Add(this.separator);
                        this.MenuItems.Add(this.moreMenuItem);
                        break;
                    }

                    Column column = model.Columns[i];
                    var item = new MenuItem(column.Text) { Checked = column.Visible };
                    item.Click += (sender, args) =>
                    {
                        if (ReferenceEquals((this.SourceControl as Table)?.ColumnModel, model) && model.Columns.IndexOf(column) >= 0)
                            column.Visible = !item.Checked;
                    };

                    this.columnItems.Add(item);
                    this.MenuItems.Add(item);
                }
            }

            base.OnPopup(e);
        }


        /// <summary>
        /// 
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void moreMenuItem_Click(object sender, EventArgs e)
        {
            ColumnModel model = (this.SourceControl as Table)?.ColumnModel;
            if (model == null)
                return;

            using (var dialog = new ShowColumnsDialog())
            {
                dialog.AddColumns(model);
                dialog.ShowDialog(this.SourceControl);
            }
        }

        #endregion


        #region ShowColumnsDialog

        #endregion
    }
}
