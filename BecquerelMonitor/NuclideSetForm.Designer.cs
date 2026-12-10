using BecquerelMonitor.Properties;

namespace BecquerelMonitor
{
    partial class NuclideSetForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(NuclideSetForm));
            XPTable.Models.DataSourceColumnBinder dataSourceColumnBinder3 = new XPTable.Models.DataSourceColumnBinder();
            XPTable.Renderers.DragDropRenderer dragDropRenderer3 = new XPTable.Renderers.DragDropRenderer();
            XPTable.Models.DataSourceColumnBinder dataSourceColumnBinder1 = new XPTable.Models.DataSourceColumnBinder();
            XPTable.Renderers.DragDropRenderer dragDropRenderer1 = new XPTable.Renderers.DragDropRenderer();
            this.buttonClose = new System.Windows.Forms.Button();
            this.buttonSave = new System.Windows.Forms.Button();
            this.groupBoxEdit = new System.Windows.Forms.GroupBox();
            this.labelFilter = new System.Windows.Forms.Label();
            this.textBoxFilter = new System.Windows.Forms.TextBox();
            this.tableNuclides = new XPTable.Models.Table();
            this.columnModelNuclides = new XPTable.Models.ColumnModel();
            this.columnNuclideIncluded = new XPTable.Models.CheckBoxColumn();
            this.columnNuclideName = new XPTable.Models.TextColumn();
            this.columnNuclideEnergy = new XPTable.Models.TextColumn();
            this.tableModelNuclides = new XPTable.Models.TableModel();
            this.buttonDeleteSet = new System.Windows.Forms.Button();
            this.labelNuclides = new System.Windows.Forms.Label();
            this.buttonAddSet = new System.Windows.Forms.Button();
            this.labelSets = new System.Windows.Forms.Label();
            this.tableSets = new XPTable.Models.Table();
            this.columnModelSets = new XPTable.Models.ColumnModel();
            this.columnSetName = new XPTable.Models.TextColumn();
            this.columnSetHideUnknown = new XPTable.Models.CheckBoxColumn();
            this.columnSetIntensityLines = new XPTable.Models.CheckBoxColumn();
            this.tableModelSets = new XPTable.Models.TableModel();
            this.labelAssignColor = new System.Windows.Forms.Label();
            this.assignColorComboBox = new global::ColorComboBox.ColorComboBox();
            this.buttonAssignColor = new System.Windows.Forms.Button();
            this.groupBoxEdit.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.tableNuclides)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.tableSets)).BeginInit();
            this.SuspendLayout();
            // 
            // buttonClose
            // 
            resources.ApplyResources(this.buttonClose, "buttonClose");
            this.buttonClose.Name = "buttonClose";
            this.buttonClose.UseVisualStyleBackColor = true;
            this.buttonClose.Click += new System.EventHandler(this.buttonClose_Click);
            // 
            // buttonSave
            // 
            resources.ApplyResources(this.buttonSave, "buttonSave");
            this.buttonSave.Name = "buttonSave";
            this.buttonSave.UseVisualStyleBackColor = true;
            this.buttonSave.Click += new System.EventHandler(this.buttonSave_Click);
            // 
            // groupBoxEdit
            // 
            resources.ApplyResources(this.groupBoxEdit, "groupBoxEdit");
            this.groupBoxEdit.Controls.Add(this.labelFilter);
            this.groupBoxEdit.Controls.Add(this.textBoxFilter);
            this.groupBoxEdit.Controls.Add(this.tableNuclides);
            this.groupBoxEdit.Controls.Add(this.buttonDeleteSet);
            this.groupBoxEdit.Controls.Add(this.labelNuclides);
            this.groupBoxEdit.Controls.Add(this.buttonAddSet);
            this.groupBoxEdit.Controls.Add(this.labelSets);
            this.groupBoxEdit.Controls.Add(this.tableSets);
            this.groupBoxEdit.Controls.Add(this.labelAssignColor);
            this.groupBoxEdit.Controls.Add(this.assignColorComboBox);
            this.groupBoxEdit.Controls.Add(this.buttonAssignColor);
            this.groupBoxEdit.Name = "groupBoxEdit";
            this.groupBoxEdit.TabStop = false;
            // 
            // labelFilter
            // 
            resources.ApplyResources(this.labelFilter, "labelFilter");
            this.labelFilter.Name = "labelFilter";
            // 
            // textBoxFilter
            // 
            resources.ApplyResources(this.textBoxFilter, "textBoxFilter");
            this.textBoxFilter.Name = "textBoxFilter";
            this.textBoxFilter.TextChanged += new System.EventHandler(this.textBoxFilter_TextChanged);
            // 
            // tableNuclides
            // 
            resources.ApplyResources(this.tableNuclides, "tableNuclides");
            this.tableNuclides.BorderColor = System.Drawing.Color.Black;
            this.tableNuclides.ColumnModel = this.columnModelNuclides;
            this.tableNuclides.DataMember = null;
            this.tableNuclides.DataSourceColumnBinder = dataSourceColumnBinder3;
            dragDropRenderer3.ForeColor = System.Drawing.Color.Red;
            this.tableNuclides.DragDropRenderer = dragDropRenderer3;
            this.tableNuclides.GridLinesContrainedToData = false;
            this.tableNuclides.Name = "tableNuclides";
            this.tableNuclides.TableModel = this.tableModelNuclides;
            this.tableNuclides.UnfocusedBorderColor = System.Drawing.Color.Black;
            this.tableNuclides.CellCheckChanged += new XPTable.Events.CellCheckBoxEventHandler(this.tableNuclides_CellCheckChanged);
            this.tableNuclides.HeaderClick += new XPTable.Events.HeaderMouseEventHandler(this.tableNuclides_HeaderClick);
            // 
            // columnModelNuclides
            // 
            this.columnModelNuclides.Columns.AddRange(new XPTable.Models.Column[] {
            this.columnNuclideIncluded,
            this.columnNuclideName,
            this.columnNuclideEnergy});
            // 
            // columnNuclideIncluded
            // 
            this.columnNuclideIncluded.IsTextTrimmed = false;
            this.columnNuclideIncluded.Resizable = false;
            this.columnNuclideIncluded.Selectable = false;
            this.columnNuclideIncluded.Sortable = false;
            resources.ApplyResources(this.columnNuclideIncluded, "columnNuclideIncluded");
            // 
            // columnNuclideName
            // 
            this.columnNuclideName.Editable = false;
            this.columnNuclideName.IsTextTrimmed = false;
            this.columnNuclideName.Selectable = false;
            this.columnNuclideName.Sortable = false;
            resources.ApplyResources(this.columnNuclideName, "columnNuclideName");
            //
            // columnNuclideEnergy
            //
            this.columnNuclideEnergy.Editable = false;
            this.columnNuclideEnergy.IsTextTrimmed = false;
            this.columnNuclideEnergy.Selectable = false;
            this.columnNuclideEnergy.Sortable = false;
            resources.ApplyResources(this.columnNuclideEnergy, "columnNuclideEnergy");
            // 
            // buttonDeleteSet
            // 
            resources.ApplyResources(this.buttonDeleteSet, "buttonDeleteSet");
            this.buttonDeleteSet.Name = "buttonDeleteSet";
            this.buttonDeleteSet.UseVisualStyleBackColor = true;
            this.buttonDeleteSet.Click += new System.EventHandler(this.buttonDeleteSet_Click);
            // 
            // labelNuclides
            // 
            resources.ApplyResources(this.labelNuclides, "labelNuclides");
            this.labelNuclides.Name = "labelNuclides";
            // 
            // buttonAddSet
            // 
            resources.ApplyResources(this.buttonAddSet, "buttonAddSet");
            this.buttonAddSet.Name = "buttonAddSet";
            this.buttonAddSet.UseVisualStyleBackColor = true;
            this.buttonAddSet.Click += new System.EventHandler(this.buttonAddSet_Click);
            // 
            // labelSets
            // 
            resources.ApplyResources(this.labelSets, "labelSets");
            this.labelSets.Name = "labelSets";
            // 
            // tableSets
            // 
            resources.ApplyResources(this.tableSets, "tableSets");
            this.tableSets.BorderColor = System.Drawing.Color.Black;
            this.tableSets.ColumnModel = this.columnModelSets;
            this.tableSets.DataMember = null;
            this.tableSets.DataSourceColumnBinder = dataSourceColumnBinder1;
            dragDropRenderer1.ForeColor = System.Drawing.Color.Red;
            this.tableSets.DragDropRenderer = dragDropRenderer1;
            this.tableSets.GridLinesContrainedToData = false;
            this.tableSets.Name = "tableSets";
            this.tableSets.TableModel = this.tableModelSets;
            this.tableSets.UnfocusedBorderColor = System.Drawing.Color.Black;
            this.tableSets.CellCheckChanged += new XPTable.Events.CellCheckBoxEventHandler(this.tableSets_CellCheckChanged);
            this.tableSets.EditingStopped += new XPTable.Events.CellEditEventHandler(this.tableSets_EditingStopped);
            this.tableSets.SelectionChanged += new XPTable.Events.SelectionEventHandler(this.tableSets_SelectionChanged);
            // 
            // columnModelSets
            // 
            this.columnModelSets.Columns.AddRange(new XPTable.Models.Column[] {
            this.columnSetName,
            this.columnSetHideUnknown,
            this.columnSetIntensityLines});
            // 
            // columnSetName
            // 
            this.columnSetName.IsTextTrimmed = false;
            this.columnSetName.Sortable = false;
            resources.ApplyResources(this.columnSetName, "columnSetName");
            // 
            // columnSetHideUnknown
            // 
            this.columnSetHideUnknown.Alignment = XPTable.Models.ColumnAlignment.Center;
            this.columnSetHideUnknown.DrawText = false;
            this.columnSetHideUnknown.IsTextTrimmed = false;
            this.columnSetHideUnknown.Sortable = false;
            resources.ApplyResources(this.columnSetHideUnknown, "columnSetHideUnknown");
            //
            // columnSetIntensityLines
            //
            this.columnSetIntensityLines.Alignment = XPTable.Models.ColumnAlignment.Center;
            this.columnSetIntensityLines.DrawText = false;
            this.columnSetIntensityLines.IsTextTrimmed = false;
            this.columnSetIntensityLines.Sortable = false;
            resources.ApplyResources(this.columnSetIntensityLines, "columnSetIntensityLines");
            //
            // labelAssignColor, assignColorComboBox, buttonAssignColor
            //
            // Ряд стоит под таблицей наборов и размечен здесь числами, а не
            // через resources.ApplyResources: подписи берутся из общих ресурсов,
            // где у них уже есть русская пара, и правка не требует трогать оба
            // resx формы. Привязка Bottom|Left — та же, что у кнопок ниже:
            // таблица растёт вместе с окном, а ряд остаётся при ней.
            this.labelAssignColor.AutoSize = true;
            this.labelAssignColor.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            this.labelAssignColor.Location = new System.Drawing.Point(6, 344);
            this.labelAssignColor.Name = "labelAssignColor";
            this.labelAssignColor.Text = Resources.NuclideSetAssignColor;
            this.assignColorComboBox.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            this.assignColorComboBox.Location = new System.Drawing.Point(140, 340);
            this.assignColorComboBox.Name = "assignColorComboBox";
            this.assignColorComboBox.Size = new System.Drawing.Size(103, 23);
            this.assignColorComboBox.Extended = true;
            this.buttonAssignColor.Anchor = System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left;
            this.buttonAssignColor.Location = new System.Drawing.Point(250, 340);
            this.buttonAssignColor.Size = new System.Drawing.Size(102, 23);
            this.buttonAssignColor.Name = "buttonAssignColor";
            // Красить некого, пока набор не выбран, — как и у «Удалить набор».
            this.buttonAssignColor.Enabled = false;
            this.buttonAssignColor.Text = Resources.NuclideSetAssignColorButton;
            this.buttonAssignColor.UseVisualStyleBackColor = true;
            this.buttonAssignColor.Click += new System.EventHandler(this.buttonAssignColor_Click);
            //
            // NuclideSetForm
            //
            resources.ApplyResources(this, "$this");
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.Controls.Add(this.groupBoxEdit);
            this.Controls.Add(this.buttonSave);
            this.Controls.Add(this.buttonClose);
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "NuclideSetForm";
            this.FormClosing += new System.Windows.Forms.FormClosingEventHandler(this.NuclideSetForm_FormClosing);
            this.groupBoxEdit.ResumeLayout(false);
            this.groupBoxEdit.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.tableNuclides)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.tableSets)).EndInit();
            this.ResumeLayout(false);

        }

        #endregion
        private System.Windows.Forms.Button buttonClose;
        private System.Windows.Forms.Button buttonSave;
        private System.Windows.Forms.GroupBox groupBoxEdit;
        private XPTable.Models.Table tableNuclides;
        private System.Windows.Forms.Button buttonDeleteSet;
        private System.Windows.Forms.Label labelNuclides;
        private System.Windows.Forms.Button buttonAddSet;
        private System.Windows.Forms.Label labelSets;
        private XPTable.Models.Table tableSets;
        private XPTable.Models.ColumnModel columnModelNuclides;
        private XPTable.Models.CheckBoxColumn columnNuclideIncluded;
        private XPTable.Models.TextColumn columnNuclideName;
        private XPTable.Models.TextColumn columnNuclideEnergy;
        private XPTable.Models.ColumnModel columnModelSets;
        private XPTable.Models.TextColumn columnSetName;
        private XPTable.Models.TableModel tableModelSets;
        private XPTable.Models.TableModel tableModelNuclides;
        private XPTable.Models.CheckBoxColumn columnSetHideUnknown;
        private XPTable.Models.CheckBoxColumn columnSetIntensityLines;
        private System.Windows.Forms.TextBox textBoxFilter;
        private System.Windows.Forms.Label labelFilter;
        private System.Windows.Forms.Label labelAssignColor;
        private global::ColorComboBox.ColorComboBox assignColorComboBox;
        private System.Windows.Forms.Button buttonAssignColor;
    }
}