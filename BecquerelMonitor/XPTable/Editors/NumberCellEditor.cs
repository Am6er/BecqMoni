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
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

using XPTable.Events;
using XPTable.Models;
using XPTable.Renderers;
using XPTable.Win32;

namespace XPTable.Editors
{
    /// <summary>
    /// A class for editing Cells that contain numbers
    /// </summary>
    public class NumberCellEditor : CellEditor, IEditorUsesRendererButtons
    {
        #region Class Data
        /// <summary>
        /// ID number for the up button
        /// </summary>
        protected static readonly int UpButtonID = 1;

        /// <summary>
        /// ID number for the down button
        /// </summary>
        protected static readonly int DownButtonID = 2;

        /// <summary>
        /// The current value of the editor
        /// </summary>
        private decimal currentValue;

        // Preserve the original value until the user supplies a representable replacement.
        private bool keepOriginalValue;

        /// <summary>
        /// The value to increment or decrement when the up or down buttons are clicked
        /// </summary>
        private decimal increment;

        /// <summary>
        /// The maximum value for the editor
        /// </summary>
        private decimal maximum;

        /// <summary>
        /// The inximum value for the editor
        /// </summary>
        private decimal minimum;

        /// <summary>
        /// A string that specifies how editors value is formatted
        /// </summary>
        private string format;

        /// <summary>
        /// The amount the mouse wheel has moved
        /// </summary>
        private int wheelDelta;

        /// <summary>
        /// Indicates whether the arrow keys should be passed to the editor
        /// </summary>
        private bool interceptArrowKeys;

        /// <summary>
        /// Specifies whether the editors text value is changing
        /// </summary>
        private bool changingText;

        /// <summary>
        /// Initial interval between timer events
        /// </summary>
        private const int TimerInterval = 500;

        /// <summary>
        /// Current interval between timer events
        /// </summary>
        private int interval;

        /// <summary>
        /// Indicates whether the user has changed the editors value
        /// </summary>
        private bool userEdit;

        /// <summary>
        /// The bounding Rectangle of the up and down buttons
        /// </summary>
        private Rectangle buttonBounds;

        /// <summary>
        /// The id of the button that was pressed
        /// </summary>
        private int buttonID;

        /// <summary>
        /// Timer to to fire button presses at regular intervals while 
        /// a button is pressed
        /// </summary>
        private Timer timer;
        private int editVersion;
        #endregion

        #region Events
        /// <summary>
        /// Occurs when the CellEditor is just about to change the value
        /// </summary>
        public event NumericCellEditEventHandler BeforeChange;

        /// <summary>
        /// Raises the BeforeChange event
        /// </summary>
        /// <param name="e">A CellEditEventArgs that contains the event data</param>
        protected virtual void OnBeforeChange(NumericCellEditEventArgs e)
        {
            if (this.BeforeChange != null)
                this.BeforeChange(this, e);
        }
        #endregion

        #region Constructor
        /// <summary>
        /// Initializes a new instance of the NumberCellEditor class with default settings
        /// </summary>
        public NumberCellEditor()
        {
            TextBox textbox = new TextBox();
            textbox.AutoSize = false;
            textbox.BorderStyle = BorderStyle.None;
            this.Control = textbox;

            this.currentValue = new decimal(0);
            this.increment = new decimal(1);
            this.minimum = new decimal(0);
            this.maximum = new decimal(100);
            this.format = "G";

            this.wheelDelta = 0;
            this.interceptArrowKeys = true;
            this.userEdit = false;
            this.changingText = false;
            this.buttonBounds = Rectangle.Empty;
            this.buttonID = 0;
            this.interval = TimerInterval;
        }
        #endregion

        #region Methods

        /// <summary>
        /// Prepares the CellEditor to edit the specified Cell
        /// </summary>
        /// <param name="cell">The Cell to be edited</param>
        /// <param name="table">The Table that contains the Cell</param>
        /// <param name="cellPos">A CellPos representing the position of the Cell</param>
        /// <param name="cellRect">The Rectangle that represents the Cells location and size</param>
        /// <param name="userSetEditorValues">Specifies whether the ICellEditors 
        /// starting value has already been set by the user</param>
        /// <returns>true if the ICellEditor can continue editing the Cell, false otherwise</returns>
        public override bool PrepareForEditing(Cell cell, Table table, CellPos cellPos, Rectangle cellRect, bool userSetEditorValues)
        {
            //
            if (!(table.ColumnModel.Columns[cellPos.Column] is NumberColumn))
            {
                throw new InvalidOperationException("Cannot edit Cell as NumberCellEditor can only be used with a NumberColumn");
            }

            if (!(table.ColumnModel.GetCellRenderer(cellPos.Column) is NumberCellRenderer))
            {
                throw new InvalidOperationException("Cannot edit Cell as NumberCellEditor can only be used with a NumberColumn that uses a NumberCellRenderer");
            }

            this.Minimum = ((NumberColumn)table.ColumnModel.Columns[cellPos.Column]).Minimum;
            this.Maximum = ((NumberColumn)table.ColumnModel.Columns[cellPos.Column]).Maximum;
            this.Increment = ((NumberColumn)table.ColumnModel.Columns[cellPos.Column]).Increment;

            this.keepOriginalValue = false;
            return base.PrepareForEditing(cell, table, cellPos, cellRect, userSetEditorValues);
        }


        /// <summary>
        /// Sets the initial value of the editor based on the contents of 
        /// the Cell being edited
        /// </summary>
        protected override void SetEditValue()
        {
            this.UserEdit = false;
            try
            {
                this.currentValue = Convert.ToDecimal(this.EditingCell.Data, CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is OverflowException || ex is FormatException || ex is InvalidCastException)
            {
                this.keepOriginalValue = true;
                this.currentValue = this.minimum;
            }
            this.UpdateEditText();
        }


        /// <summary>
        /// Sets the contents of the Cell being edited based on the value 
        /// in the editor
        /// </summary>
        protected override void SetCellValue()
        {
            decimal value = this.Value;
            if (!this.keepOriginalValue)
            {
                this.EditingCell.Data = value;
            }
        }


        /// <summary>
        /// Starts editing the Cell
        /// </summary>
        public override void StartEditing()
        {
            this.editVersion++;
            this.TextBox.MouseWheel += new MouseEventHandler(OnMouseWheel);
            this.TextBox.KeyDown += new KeyEventHandler(OnTextBoxKeyDown);
            this.TextBox.KeyPress += new KeyPressEventHandler(OnTextBoxKeyPress);
            this.TextBox.TextChanged += this.OnTextBoxTextChanged;
            this.TextBox.LostFocus += new EventHandler(OnTextBoxLostFocus);

            base.StartEditing();

            this.TextBox.Focus();
        }


        /// <summary>
        /// Stops editing the Cell and commits any changes
        /// </summary>
        public override void StopEditing()
        {
            this.editVersion++;
            this.EndButtonRepeat();
            this.TextBox.MouseWheel -= new MouseEventHandler(OnMouseWheel);
            this.TextBox.KeyDown -= new KeyEventHandler(OnTextBoxKeyDown);
            this.TextBox.KeyPress -= new KeyPressEventHandler(OnTextBoxKeyPress);
            this.TextBox.TextChanged -= this.OnTextBoxTextChanged;
            this.TextBox.LostFocus -= new EventHandler(OnTextBoxLostFocus);

            base.StopEditing();
        }


        /// <summary>
        /// Stops editing the Cell and ignores any changes
        /// </summary>
        public override void CancelEditing()
        {
            this.editVersion++;
            this.EndButtonRepeat();
            this.TextBox.MouseWheel -= new MouseEventHandler(OnMouseWheel);
            this.TextBox.KeyDown -= new KeyEventHandler(OnTextBoxKeyDown);
            this.TextBox.KeyPress -= new KeyPressEventHandler(OnTextBoxKeyPress);
            this.TextBox.TextChanged -= this.OnTextBoxTextChanged;
            this.TextBox.LostFocus -= new EventHandler(OnTextBoxLostFocus);

            base.CancelEditing();
        }


        /// <summary>
        /// Sets the location and size of the CellEditor
        /// </summary>
        /// <param name="cellRect">A Rectangle that represents the size and location 
        /// of the Cell being edited</param>
        protected override void SetEditLocation(Rectangle cellRect)
        {
            // calc the size of the textbox
            ICellRenderer renderer = this.EditingTable.ColumnModel.GetCellRenderer(this.EditingCellPos.Column);
            int buttonWidth = ((NumberCellRenderer)renderer).ButtonWidth;

            this.TextBox.Size = new Size(cellRect.Width - 1 - buttonWidth, cellRect.Height - 1);

            // calc the location of the textbox
            this.TextBox.Location = cellRect.Location;
            this.buttonBounds = new Rectangle(this.TextBox.Left + 1, this.TextBox.Top, buttonWidth, this.TextBox.Height);

            if (((NumberColumn)this.EditingTable.ColumnModel.Columns[this.EditingCellPos.Column]).UpDownAlign == LeftRightAlignment.Left)
            {
                this.TextBox.Location = new Point(cellRect.Left + buttonWidth, cellRect.Top);
                this.buttonBounds.Location = new Point(cellRect.Left, cellRect.Top);
            }
        }


        /// <summary>
        /// Simulates the up button being pressed
        /// </summary>
        protected void UpButton()
        {
            if (this.UserEdit)
            {
                this.ParseEditText();
            }

            decimal num = this.currentValue;

            if (num > (new decimal(-1, -1, -1, false, 0) - this.increment))
            {
                num = new decimal(-1, -1, -1, false, 0);
            }
            else
            {
                num += this.increment;

                if (num > this.maximum)
                {
                    num = this.maximum;
                }
            }

            //Cell source, ICellEditor editor, Table table, int row, int column, Rectangle cellRect
            NumericCellEditEventArgs e = new NumericCellEditEventArgs(this.cell, this, this.table, this.cell.Row.Index,
                this.cellPos.Column, this.cellRect, this.currentValue);
            e.NewValue = num;

            int version = this.editVersion;
            OnBeforeChange(e);

            if (!e.Cancel && version == this.editVersion && this.HasActiveEditor)
                this.Value = e.NewValue;
        }


        /// <summary>
        /// Simulates the down button being pressed
        /// </summary>
        protected void DownButton()
        {
            if (this.UserEdit)
            {
                this.ParseEditText();
            }

            decimal num = this.currentValue;

            if (num < (new decimal(-1, -1, -1, true, 0) + this.increment))
            {
                num = new decimal(-1, -1, -1, true, 0);
            }
            else
            {
                num -= this.increment;

                if (num < this.minimum)
                {
                    num = this.minimum;
                }
            }

            NumericCellEditEventArgs e = new NumericCellEditEventArgs(this.cell, this, this.table, this.cell.Row.Index,
                this.cellPos.Column, this.cellRect, this.currentValue);
            e.NewValue = num;

            int version = this.editVersion;
            OnBeforeChange(e);

            if (!e.Cancel && version == this.editVersion && this.HasActiveEditor)
                this.Value = e.NewValue;
        }


        /// <summary>
        /// Updates the editors text value to the current value
        /// </summary>
        protected void UpdateEditText()
        {
            if (this.UserEdit)
            {
                this.ParseEditText();
            }

            this.ChangingText = true;
            try
            {
                this.Control.Text = this.keepOriginalValue
                    ? string.Empty
                    : this.currentValue.ToString(this.Format, CultureInfo.InvariantCulture);
            }
            finally
            {
                this.ChangingText = false;
            }
        }


        /// <summary>
        /// Checks the current value and updates the editors text value
        /// </summary>
        protected virtual void ValidateEditText()
        {
            this.ParseEditText();
            this.UpdateEditText();
        }


        /// <summary>
        /// Converts the editors current value to a number
        /// </summary>
        protected void ParseEditText()
        {
            this.UserEdit = false;
            try
            {
                // (A244) Printed with a dot -> read back with a dot. The styles are the ones
                //   decimal.Parse(string) uses MINUS AllowThousands: under the invariant
                //   culture the group separator is a comma, and allowing it would turn a
                //   typed "1,5" into 15 without a word.
                this.Value = this.Constrain(decimal.Parse(this.Control.Text,
                                                          NumberStyles.Number & ~NumberStyles.AllowThousands,
                                                          CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                return;
            }
        }


        /// <summary>
        /// Ensures that the specified value is between the editors Maximun and 
        /// Minimum values
        /// </summary>
        /// <param name="value">The value to be checked</param>
        /// <returns>A value is between the editors Maximun and Minimum values</returns>
        private decimal Constrain(decimal value)
        {
            if (value < this.minimum)
            {
                value = this.minimum;
            }

            if (value > this.maximum)
            {
                value = this.maximum;
            }

            return value;
        }


        /// <summary>
        /// Starts the Timer
        /// </summary>
        protected void StartTimer()
        {
            if (this.timer == null)
            {
                this.timer = new Timer();
                this.timer.Tick += new EventHandler(this.TimerHandler);
            }

            this.interval = TimerInterval;
            this.timer.Interval = this.interval;
            this.timer.Start();
        }


        /// <summary>
        /// Stops the Timer
        /// </summary>
        protected void StopTimer()
        {
            if (this.timer != null)
            {
                this.timer.Stop();
                this.timer.Dispose();
                this.timer = null;
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets the TextBox used to edit the Cells contents
        /// </summary>
        public TextBox TextBox
        {
            get
            {
                return this.Control as TextBox;
            }
        }


        /// <summary>
        /// Gets or sets the editors current value
        /// </summary>
        protected decimal Value
        {
            get
            {
                if (this.UserEdit)
                    this.ValidateEditText();

                return this.currentValue;
            }

            set
            {
                if (this.keepOriginalValue || value != this.currentValue)
                {
                    this.keepOriginalValue = false;
                    if (value < this.minimum)
                        value = this.minimum;

                    if (value > this.maximum)
                        value = this.maximum;

                    this.currentValue = value;

                    this.UpdateEditText();
                }
            }
        }

        /// <summary>
        /// Gets or sets the value to increment or decrement when the up or down 
        /// buttons are clicked
        /// </summary>
        protected decimal Increment
        {
            get
            {
                return this.increment;
            }

            set
            {
                if (value < new decimal(0))
                {
                    throw new ArgumentException("increment must be greater than zero");
                }

                this.increment = value;
            }
        }


        /// <summary>
        /// Gets or sets the maximum value for the editor
        /// </summary>
        protected decimal Maximum
        {
            get
            {
                return this.maximum;
            }

            set
            {
                this.maximum = value;

                if (this.minimum > this.maximum)
                {
                    this.minimum = this.maximum;
                }
            }
        }


        /// <summary>
        /// Gets or sets the minimum value for the editor
        /// </summary>
        protected decimal Minimum
        {
            get
            {
                return this.minimum;
            }

            set
            {
                this.minimum = value;

                if (this.minimum > this.maximum)
                {
                    this.maximum = value;
                }
            }
        }


        /// <summary>
        /// Gets or sets the string that specifies how the editors contents 
        /// are formatted
        /// </summary>
        protected string Format
        {
            get
            {
                return this.format;
            }

            set
            {
                if (value == null)
                {
                    throw new ArgumentNullException("value");
                }

                this.format = value;

                this.UpdateEditText();
            }
        }


        /// <summary>
        /// Gets or sets whether the editors text is being updated
        /// </summary>
        protected bool ChangingText
        {
            get
            {
                return this.changingText;
            }

            set
            {
                this.changingText = value;
            }
        }


        /// <summary>
        /// Gets or sets whether the arrow keys should be passed to the editor
        /// </summary>
        public bool InterceptArrowKeys
        {
            get
            {
                return this.interceptArrowKeys;
            }

            set
            {
                this.interceptArrowKeys = value;
            }
        }


        /// <summary>
        /// Gets or sets whether the user has changed the editors value
        /// </summary>
        protected bool UserEdit
        {
            get
            {
                return this.userEdit;
            }
            set
            {
                this.userEdit = value;
            }
        }

        #endregion

        #region Events
        /// <summary>
        /// Handler for the editors TextBox.MouseWheel event
        /// </summary>
        /// <param name="sender">The object that raised the event</param>
        /// <param name="e">A MouseEventArgs that contains the event data</param>
        protected internal virtual void OnMouseWheel(object sender, MouseEventArgs e)
        {
            bool up = true;

            this.wheelDelta += e.Delta;

            if (Math.Abs(this.wheelDelta) >= 120)
            {
                if (this.wheelDelta < 0)
                    up = false;

                if (up)
                    this.UpButton();
                else
                    this.DownButton();

                this.wheelDelta = 0;
            }
        }

        /// <summary>
        /// Handler for the editors TextBox.KeyDown event
        /// </summary>
        /// <param name="sender">The object that raised the event</param>
        /// <param name="e">A KeyEventArgs that contains the event data</param>
        protected virtual void OnTextBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (this.interceptArrowKeys)
            {
                if (e.KeyData == Keys.Up)
                {
                    this.UpButton();

                    e.Handled = true;
                }
                else if (e.KeyData == Keys.Down)
                {
                    this.DownButton();

                    e.Handled = true;
                }
            }

            if (e.KeyCode == Keys.Return && this.UserEdit)
                this.ValidateEditText();
        }

        /// <summary>
        /// Handler for the editors TextBox.KeyPress event
        /// </summary>
        /// <param name="sender">The object that raised the event</param>
        /// <param name="e">A KeyPressEventArgs that contains the event data</param>
        protected virtual void OnTextBoxKeyPress(object sender, KeyPressEventArgs e)
        {
            char enter = AsciiChars.CarriageReturn;
            char escape = AsciiChars.Escape;
            char tab = AsciiChars.HorizontalTab;
            // netus fix by Richard Sadler on 2006-01-13 - added backspace key
            char backspace = AsciiChars.Backspace;

            // (A244) The keys that may be typed come from the INVARIANT culture, so
            // that what can be entered is exactly what ParseEditText() reads back.
            // The group separator is deliberately no longer accepted: invariant it is
            // a comma, i.e. the very character a Russian or German user types meaning
            // a decimal point, and taking it would silently make "1,5" into 15.
            NumberFormatInfo info = CultureInfo.InvariantCulture.NumberFormat;

            string decimalSeparator = info.NumberDecimalSeparator;
            string negativeSign = info.NegativeSign;
            string character = e.KeyChar.ToString(CultureInfo.InvariantCulture);

            // netus fix by Richard Sadler on 2006-01-13 - added backspace key
            if ((!char.IsDigit(e.KeyChar) && !character.Equals(decimalSeparator)) &&
                !character.Equals(negativeSign) && (e.KeyChar != tab) && (e.KeyChar != backspace))
            {
                if ((Control.ModifierKeys & (Keys.Alt | Keys.Control)) == Keys.None)
                {
                    e.Handled = true;

                    if (e.KeyChar == enter)
                    {
                        if (this.EditingTable != null)
                            this.EditingTable.StopEditing();
                    }
                    else if (e.KeyChar == escape)
                    {
                        if (this.EditingTable != null)
                            this.EditingTable.CancelEditing();
                    }
                    else
                    {
                        NativeMethods.MessageBeep(0 /*MB_OK*/);
                    }
                }
            }
        }

        private void OnTextBoxTextChanged(object sender, EventArgs e)
        {
            if (!this.ChangingText) this.UserEdit = true;
        }

        /// <summary>
        /// Handler for the editors TextBox.LostFocus event
        /// </summary>
        /// <param name="sender">The object that raised the event</param>
        /// <param name="e">An EventArgs that contains the event data</param>
        protected virtual void OnTextBoxLostFocus(object sender, EventArgs e)
        {
            if (this.UserEdit)
                this.ValidateEditText();

            if (this.EditingTable != null)
                this.EditingTable.StopEditing();
        }

        /// <summary>
        /// Handler for the editors buttons MouseDown event
        /// </summary>
        /// <param name="sender">The object that raised the event</param>
        /// <param name="e">A CellMouseEventArgs that contains the event data</param>
        public void OnEditorButtonMouseDown(object sender, CellMouseEventArgs e)
        {
            if (!this.HasActiveEditor || e.Button != MouseButtons.Left) return;
            int version = this.editVersion;

            if (e.Y < this.buttonBounds.Top + (this.buttonBounds.Height / 2))
            {
                this.buttonID = UpButtonID;

                this.UpButton();
            }
            else
            {
                this.buttonID = DownButtonID;

                this.DownButton();
            }

            if (version == this.editVersion && this.HasActiveEditor) this.StartTimer();
        }

        /// <summary>
        /// Handler for the editors buttons MouseUp event
        /// </summary>
        /// <param name="sender">The object that raised the event</param>
        /// <param name="e">A CellMouseEventArgs that contains the event data</param>
        public void OnEditorButtonMouseUp(object sender, CellMouseEventArgs e)
        {
            this.EndButtonRepeat();
        }

        internal void OnOwnerDisposing()
        {
            this.editVersion++;
            this.EndButtonRepeat();
        }

        private bool HasActiveEditor => this.IsEditing && !this.EditingTable.IsDisposed && !this.EditingTable.Disposing;

        private void EndButtonRepeat()
        {
            this.StopTimer();

            this.buttonID = 0;
        }

        /// <summary>
        /// Handler for the editors Timer event
        /// </summary>
        /// <param name="sender">The object that raised the event</param>
        /// <param name="e">An EventArgs that contains the event data</param>
        private void TimerHandler(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, this.timer) || this.timer == null) return;
            if (buttonID == 0 || !this.HasActiveEditor
                || (System.Windows.Forms.Control.MouseButtons & MouseButtons.Left) == 0)
            {
                this.EndButtonRepeat();

                return;
            }

            if (buttonID == UpButtonID)
                this.UpButton();
            else
                this.DownButton();

            if (!ReferenceEquals(sender, this.timer)) return;
            if (!this.HasActiveEditor)
            {
                this.EndButtonRepeat();
                return;
            }
            this.interval *= 7;
            this.interval /= 10;

            if (this.interval < 1)
                this.interval = 1;

            this.timer.Interval = this.interval;
        }
        #endregion
    }
}
