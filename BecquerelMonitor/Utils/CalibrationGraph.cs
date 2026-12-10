using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Security.Policy;
using System.Windows.Forms;
using BecquerelMonitor.Properties;

namespace BecquerelMonitor.Utils
{
    /// <summary>
    /// График калибровки по энергии — ВИД окна графиков калибровки
    /// (<see cref="CalibrationGraphWindow"/>), а не окно.
    ///
    /// (`AMBER283`, 02.11.2026) Amber, консоль, дословно: «Графики смотрят в похожие
    /// классы, их можно объединить в одну кнопку а в самом открытом окне выбирать
    /// Energy/FWHM в combobox.» Прежде это был отдельный <c>Form</c> со своей кнопкой
    /// «График» на панели «Калибровка»; теперь — <c>UserControl</c>, который окно
    /// показывает по выбору «Энергия» в списке. Рисование, оси, точки, подписи,
    /// перетаскивание точки и контекстное меню («Сохранить новые точки», «Отменить
    /// изменения») — прежние, без правок. Заголовок окна — <c>Text</c> вида (resx).
    /// </summary>
    public partial class CalibrationGraph : UserControl
    {
        public CalibrationGraph()
        {
            InitializeComponent();
            this.DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint, true);
            SetStyle(ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            // (`AMBER283`) Вид живёт в окне с изменяемым размером: оси и кривая —
            // от размера клиента, и при растяжении перерисовывается всё поле.
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public CalibrationGraph(MainForm mainForm)
            : this()
        {
            this.mainForm = mainForm;
        }

        MainForm mainForm;
        GlobalConfigManager globalConfigManager = GlobalConfigManager.GetInstance();
        int width;
        int height;
        int startwidth = 10;
        int startheight = 10;
        int maxChannels;
        CalibrationPoint glowPoint;
        int mouseX = 0;
        int mouseY = 0;
        bool recalcPoly = true;
        bool polycorrect = false;
        bool formloading = true;
        double maxEnergy;
        List<CalibrationPoint> points, originalpoints;
        PolynomialEnergyCalibration calibration, originalcalibration;
        int polyorder;
        bool weights = false;

        public void SetCalibration(PolynomialEnergyCalibration calibration, int maxchannel, int order, bool useweight)
        {
            this.calibration = (PolynomialEnergyCalibration)calibration.Clone();
            this.maxChannels = maxchannel;
            this.maxEnergy = 3500.0;
            this.polyorder = order;
            this.weights = useweight;
        }

        public void SetCalibrationPoints(List<CalibrationPoint> pts)
        {
            this.points = ClonePoints(pts);
            this.originalpoints = ClonePoints(pts);
        }

        void PrepareData()
        {
            this.width = base.ClientSize.Width - startwidth;
            this.height = base.ClientSize.Height - startheight;
            this.maxEnergy = 3500.0;
        }

        void PaintBackground(Graphics g)
        {
            Color bgcolor = this.globalConfigManager.GlobalConfig.ColorConfig.BackgroundColor.Color;
            using (Brush brush = new SolidBrush(bgcolor))
            {
                g.FillRectangle(brush, this.startwidth, this.startheight, this.width - this.startwidth, this.height - this.startheight);
                using (Pen pen = new Pen(this.globalConfigManager.GlobalConfig.ColorConfig.GridColor1.Color))
                {
                    g.DrawLine(pen, this.startwidth, this.startheight, this.width, this.startheight);
                    g.DrawLine(pen, this.width, this.startheight, this.width, this.height);
                    g.DrawLine(pen, this.width, this.height, this.startwidth, this.height);
                    g.DrawLine(pen, this.startwidth, this.height, this.startwidth, this.startheight);
                }
            }
        }

        void PaintAxis(Graphics g)
        {
            int ch_step = 500;
            double en_step = 500.0;
            int x_points = this.maxChannels / ch_step;
            int y_points = (int)(this.maxEnergy / en_step);
            using (Brush brush = new SolidBrush(this.globalConfigManager.GlobalConfig.ColorConfig.AxisFigureColor.Color))
            using (Pen pen = new Pen(this.globalConfigManager.GlobalConfig.ColorConfig.GridColor1.Color))
            {
                for (int i = 1; i < x_points; i++)
                {
                    int x_high = this.ChanToPx(i * ch_step);
                    int y_high = this.startheight;
                    int x_low = x_high;
                    int y_low = this.height;
                    g.DrawLine(pen, x_high, y_high, x_low, y_low);
                    Rectangle r = new Rectangle(x_low, y_low - 16, 32, 32);
                    g.DrawString((i * ch_step).ToString(CultureInfo.InvariantCulture), this.Font, brush, r);
                }

                for (int i = 1; i < y_points; i++)
                {
                    int x_left = this.startwidth;
                    int y_left = this.height - this.EnergyToPx(i * en_step);
                    int x_right = this.width;
                    int y_right = y_left;
                    g.DrawLine(pen, x_left, y_left, x_right, y_right);
                    Rectangle r = new Rectangle(x_left, y_left - 16, 32, 32);
                    g.DrawString((i * (int)en_step).ToString(CultureInfo.InvariantCulture), this.Font, brush, r);
                }

                Rectangle rlabel = new Rectangle(this.startwidth, this.startheight, 120, 32);
                g.DrawString(Resources.ChartHeaderEnergy, this.Font, brush, rlabel);
                rlabel = new Rectangle(this.width - 60, this.height - 32, 120, 32);
                g.DrawString(Resources.ChartHeaderChannel, this.Font, brush, rlabel);
            }
        }

        void PaintChart(Graphics g)
        {
            if (this.recalcPoly)
            {
                // (`AMBER201`, мелочь 4.6, 05.10.2026) Подгонка — только когда она
                // определена: степень от 1 и не выше «точек − 1». Степень 0 (поле
                // степени панели калибровки начинается с нуля) и степень больше
                // числа точек валили решатель ПРЯМО В OnPaint — окно графика
                // падало необработанным исключением. Вне этих пределов, как и при
                // отказе решателя, кривая не пересчитывается и рисуется как
                // негодная (цвет «неверной» калибровки).
                double[] matrix = null;
                if (this.points != null && this.polyorder >= 1 && this.polyorder <= this.points.Count - 1)
                {
                    try
                    {
                        if (this.weights)
                        {
                            matrix = Utils.CalibrationSolver.SolveWeighted(points, this.polyorder);
                        }
                        else
                        {
                            matrix = Utils.CalibrationSolver.Solve(points, this.polyorder);
                        }
                    }
                    catch (Exception)
                    {
                        matrix = null;
                    }
                    if (matrix != null && matrix.Any(c => double.IsNaN(c) || double.IsInfinity(c)))
                    {
                        matrix = null;
                    }
                }
                if (matrix == null)
                {
                    this.polycorrect = false;
                }
                if (matrix != null)
                {
                    this.calibration.Coefficients = new double[matrix.Length];
                    this.calibration.PolynomialOrder = matrix.Length - 1;
                    this.calibration.Coefficients = matrix;
                    this.polycorrect = this.calibration.CheckCalibration(channels: this.maxChannels);
                }
                this.recalcPoly = false;
            }
            if (this.formloading)
            {
                this.originalcalibration = (PolynomialEnergyCalibration)this.calibration.Clone();
                this.formloading = false;
            }
            Color chartColor = this.polycorrect
                ? this.globalConfigManager.GlobalConfig.ColorConfig.ActiveSpectrumColor.Color
                : this.globalConfigManager.GlobalConfig.ColorConfig.BgDiffColor.Color;
            using (Pen pen = new Pen(chartColor))
            {
                for (int i = 0; i < this.maxChannels - 1; i++)
                {
                    if (this.height - EnergyToPx(i + 1) <= this.startheight)
                    {
                        break;
                    }
                    if (EnergyToPx(i) > 0)
                    {
                        g.DrawLine(pen, ChanToPx(i), this.height - EnergyToPx(i), ChanToPx(i + 1), this.height - EnergyToPx(i + 1));
                    }
                }
            }
        }

        void PaintPoints(Graphics g)
        {
            Brush brush = new SolidBrush(this.globalConfigManager.GlobalConfig.ColorConfig.SelectionNetColor.Color);
            Brush glowbrush = new SolidBrush(this.globalConfigManager.GlobalConfig.ColorConfig.ROIBorderColor.Color);
            Brush textbrush = new SolidBrush(this.globalConfigManager.GlobalConfig.ColorConfig.AxisFigureColor.Color);
            int r = 10;
            foreach (CalibrationPoint point in this.points)
            {
                if (this.glowPoint != null && this.glowPoint.Channel == point.Channel && this.glowPoint.Energy == point.Energy)
                {
                    g.FillEllipse(glowbrush, ChanToPx(point.Channel) - r / 2, this.height - EnergyToPx((double)point.Energy) - r / 2, r, r);
                    Rectangle label;
                    if (this.mouseX - 110 < this.startwidth)
                    {
                        label = new Rectangle(this.mouseX + 15, this.mouseY - 48, 120, 48);
                    } else
                    {
                        label = new Rectangle(this.mouseX - 120, this.mouseY - 48, 120, 48);
                    }
                        
                    // A244 / П9: числа склеивались через string.Concat(object[]) —
                    // ToString() звала сама склейка, по культуре потока. Печатаем
                    // каждое число явной инвариантной культурой.
                    string labeltext;
                    string channelText = point.Channel.ToString(CultureInfo.InvariantCulture);
                    string energyText = point.Energy.ToString(CultureInfo.InvariantCulture);
                    string deltaChannelText = ((int)(point.Channel - this.calibration.EnergyToChannel((double)point.Energy, maxCh: this.maxChannels))).ToString(CultureInfo.InvariantCulture);
                    if (!this.weights)
                    {
                        labeltext = string.Concat(
                            Resources.ChartHeaderChannel,
                            " ",
                            channelText,
                            "\n",
                            Resources.ChartHeaderEnergy,
                            " ",
                            energyText,
                            "\n",
                            Resources.Delta,
                            Resources.ChartHeaderChannel,
                            " ",
                            deltaChannelText
                         );
                    } else
                    {
                        labeltext = string.Concat(
                            Resources.ChartHeaderChannel,
                            " ",
                            channelText,
                            "\n",
                            Resources.ChartHeaderEnergy,
                            " ",
                            energyText,
                            "\n",
                            Resources.ChartHeaderWeight,
                            " ",
                            point.Count.ToString(CultureInfo.InvariantCulture),
                            "\n",
                            Resources.Delta,
                            Resources.ChartHeaderChannel,
                            " ",
                            deltaChannelText
                         );
                    }
                    g.DrawString(labeltext, this.Font, textbrush, label);
                    continue;
                }
                g.FillEllipse(brush, ChanToPx(point.Channel) - r / 2, this.height - EnergyToPx((double)point.Energy) - r / 2, r, r);
            }
            brush.Dispose();
            glowbrush.Dispose();
            textbrush.Dispose();
        }

        void WriteCalibration(Graphics g)
        {
            Brush brush = new SolidBrush(this.globalConfigManager.GlobalConfig.ColorConfig.AxisFigureColor.Color);
            Rectangle label = new Rectangle(100, this.startheight, 1000, 62);
            string functiontext = this.calibration.ToString();
            // Branches were inverted: the unweighted mode displayed WMSE and the weighted
            // mode displayed plain MSE.
            if (this.weights)
            {
                functiontext += "\n" + Resources.MSGMSE + ":" + "\n"
                    + "\t" + Resources.Default + ": " + Utils.CalibrationSolver.WMSE(this.originalcalibration.Coefficients, this.originalpoints).ToString("f4", CultureInfo.InvariantCulture) + "\n"
                    + "\t" + Resources.Current + ": " + Utils.CalibrationSolver.WMSE(this.calibration.Coefficients, this.points).ToString("f4", CultureInfo.InvariantCulture);

            } else
            {
                functiontext += "\n" + Resources.MSGMSE + ":" + "\n"
                    + "\t" + Resources.Default + ": " + Utils.CalibrationSolver.MSE(this.originalcalibration.Coefficients, this.originalpoints).ToString("f4", CultureInfo.InvariantCulture) + "\n"
                    + "\t" + Resources.Current + ": " + Utils.CalibrationSolver.MSE(this.calibration.Coefficients, this.points).ToString("f4", CultureInfo.InvariantCulture);
            }
            if (!this.polycorrect)
            {
                functiontext += "\n" + Resources.CalibrationFunctionError;
            }
            g.DrawString(functiontext, this.Font, brush, label);
            brush.Dispose();
        }

        private void CalibrationGraph_MouseMove(object sender, MouseEventArgs e)
        {
            int X = e.X;
            int Y = e.Y;
            int r = 10;
            if (this.glowPoint != null && e.Button == MouseButtons.Left)
            {
                if (X <= this.startwidth || X >= this.width) return;
                this.glowPoint.Channel = PxToChannel(X);
                this.mouseX = X;
                this.mouseY = Y;
                this.recalcPoly = true;
                base.Invalidate();
                return;
            }
            foreach (CalibrationPoint point in this.points)
            {
                if (X >= ChanToPx(point.Channel) - r / 2 && X <= ChanToPx(point.Channel) + r / 2)
                {
                    if (Y >= this.height - EnergyToPx((double)point.Energy) - r / 2 && Y <= this.height - EnergyToPx((double)point.Energy) + r / 2)
                    {
                        this.glowPoint = point;
                        this.mouseX = X;
                        this.mouseY = Y;
                        base.Invalidate();
                        return;
                    }
                }
            }
            this.glowPoint = null;
            base.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs g)
        {
            Graphics graphics = g.Graphics;
            this.PrepareData();
            this.PaintBackground(graphics);
            this.PaintAxis(graphics);
            this.PaintChart(graphics);
            this.WriteCalibration(graphics);
            this.PaintPoints(graphics);
        }

        int ChanToPx(int ch)
        {
            int plotWidth = this.width - this.startwidth;
            if (this.maxChannels <= 0 || plotWidth <= 0)
            {
                return this.startwidth;
            }

            double ratio = (double)ch / this.maxChannels;
            if (ratio <= 0.0) return this.startwidth;
            if (ratio >= 1.0) return this.width;
            return this.startwidth + (int)(plotWidth * ratio);
        }

        int EnergyToPx(int ch)
        {
            return this.EnergyToPx(this.calibration.ChannelToEnergy(ch));
        }

        double PxToEnergy(int px)
        {
            int plotHeight = this.height - this.startheight;
            if (plotHeight <= 0 || !IsFinitePositive(this.maxEnergy))
            {
                return 0.0;
            }

            return this.maxEnergy * px / plotHeight;
        }

        int PxToChannel(int px)
        {
            int plotWidth = this.width - this.startwidth;
            if (this.maxChannels <= 0 || plotWidth <= 0)
            {
                return 0;
            }

            double ratio = (double)(px - this.startwidth) / plotWidth;
            if (ratio <= 0.0) return 0;
            if (ratio >= 1.0) return this.maxChannels;
            return (int)(this.maxChannels * ratio);
        }

        private void updateCalibrationPointsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // (`AMBER201`, мелочь 4.9, 05.10.2026) В документ — КОПИЯ рабочего
            // списка графика. Прежде документ получал сам список `points`, и
            // каждое следующее перетаскивание точки на графике меняло документ
            // без «Обновить», а «Reset» возвращал график, но не документ.
            this.mainForm.ActiveDocument.ActiveResultData.CalibrationPoints = ClonePoints(this.points);
            this.originalcalibration = (PolynomialEnergyCalibration)this.calibration.Clone();
            this.originalpoints = ClonePoints(this.points);
        }

        private void resetToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.glowPoint = null;
            this.points = ClonePoints(this.originalpoints);
            this.calibration = (PolynomialEnergyCalibration)this.originalcalibration.Clone();
            this.recalcPoly = true;
            base.Invalidate();
        }

        private void CalibrationGraph_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                this.contextMenuStrip1.Show(Cursor.Position);
            }
        }

        int EnergyToPx(double energy)
        {
            int plotHeight = this.height - this.startheight;
            if (plotHeight <= 0 || !IsFinitePositive(energy) || !IsFinitePositive(this.maxEnergy))
            {
                return 0;
            }

            double ratio = energy / this.maxEnergy;
            if (ratio <= 0.0) return 0;
            if (ratio >= 1.0) return plotHeight;
            return (int)(plotHeight * ratio);
        }

        private static bool IsFinitePositive(double value)
        {
            return value > 0.0 && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        List<CalibrationPoint> ClonePoints(List<CalibrationPoint> pts)
        {
            List <CalibrationPoint> result = new List<CalibrationPoint>();
            foreach (CalibrationPoint point in pts)
            {
                CalibrationPoint p = new CalibrationPoint(point.Channel, point.Energy, point.Count);
                result.Add(p);
            }
            return result;
        }
    }
}
