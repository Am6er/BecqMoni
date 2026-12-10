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
using System.Globalization;
using System.Numerics;
using System.Windows.Forms;

using XPTable.Models;


namespace XPTable.Sorting
{
    /// <summary>
    /// An IComparer for sorting Cells that contain numbers
    /// </summary>
    public class NumberComparer : ComparerBase
    {
        #region Constructor

        /// <summary>
        /// Initializes a new instance of the NumberComparer class with the specified 
        /// TableModel, Column index and SortOrder
        /// </summary>
        /// <param name="tableModel">The TableModel that contains the data to be sorted</param>
        /// <param name="column">The index of the Column to be sorted</param>
        /// <param name="sortOrder">Specifies how the Column is to be sorted</param>
        public NumberComparer(TableModel tableModel, int column, SortOrder sortOrder) : base(tableModel, column, sortOrder)
        {

        }

        #endregion


        #region Methods

        /// <summary>
        /// Compares two cells and returns a value indicating whether one is less 
        /// than, equal to or greater than the other.
        /// </summary>
        /// <param name="cell1"></param>
        /// <param name="cell2"></param>
        /// <returns></returns>
        protected override int CompareCells(Cell cell1, Cell cell2)
        {
            object left = cell1.Data;
            object right = cell2.Data;

            if (ReferenceEquals(left, right))
                return 0;
            if (left == null)
                return -1;
            if (right == null)
                return 1;

            Type leftType = left.GetType();
            Type rightType = right.GetType();
            if (leftType == rightType)
                return left is IComparable comparable ? comparable.CompareTo(right) : 0;

            bool leftNumeric = IsNumeric(leftType);
            bool rightNumeric = IsNumeric(rightType);
            if (leftNumeric && rightNumeric)
                return CompareNumeric(left, right);
            if (leftNumeric != rightNumeric)
                return leftNumeric ? -1 : 1;

            int typeOrder = string.CompareOrdinal(leftType.AssemblyQualifiedName, rightType.AssemblyQualifiedName);
            if (typeOrder != 0)
                return typeOrder;

            // Separately loaded assemblies can have the same qualified type names.
            return leftType.TypeHandle.Value.ToInt64().CompareTo(rightType.TypeHandle.Value.ToInt64());
        }

        private static bool IsNumeric(Type type)
        {
            TypeCode code = Type.GetTypeCode(type);
            return !type.IsEnum && code >= TypeCode.SByte && code <= TypeCode.Decimal;
        }

        private static int CompareNumeric(object left, object right)
        {
            // NaN, negative infinity, finite values, and positive infinity
            // follow the order used by Double.CompareTo.
            int leftOrder = NumericOrder(left);
            int rightOrder = NumericOrder(right);
            if (leftOrder != rightOrder)
                return leftOrder.CompareTo(rightOrder);
            if (leftOrder != 2)
                return 0;

            var leftFraction = GetFraction(left);
            var rightFraction = GetFraction(right);
            return (leftFraction.numerator * rightFraction.denominator)
                .CompareTo(rightFraction.numerator * leftFraction.denominator);
        }

        private static int NumericOrder(object value)
        {
            if (!(value is double) && !(value is float))
                return 2;

            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (double.IsNaN(number))
                return 0;
            if (double.IsNegativeInfinity(number))
                return 1;
            return double.IsPositiveInfinity(number) ? 3 : 2;
        }

        private static (BigInteger numerator, BigInteger denominator) GetFraction(object value)
        {
            // Compare binary floating-point and decimal values exactly, including
            // integers that cannot round-trip through double.
            if (value is double || value is float)
            {
                long bits = BitConverter.DoubleToInt64Bits(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                int exponent = (int)((bits >> 52) & 0x7ff);
                long mantissa = bits & 0x000fffffffffffff;
                if (exponent != 0)
                    mantissa |= 0x0010000000000000;

                var numerator = new BigInteger(bits < 0 ? -mantissa : mantissa);
                int shift = exponent == 0 ? -1074 : exponent - 1075;
                return shift >= 0
                    ? (numerator << shift, BigInteger.One)
                    : (numerator, BigInteger.One << -shift);
            }

            int[] parts = decimal.GetBits(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
            BigInteger integer = unchecked((uint)parts[0]);
            integer |= new BigInteger(unchecked((uint)parts[1])) << 32;
            integer |= new BigInteger(unchecked((uint)parts[2])) << 64;
            if (parts[3] < 0)
                integer = -integer;

            int scale = (parts[3] >> 16) & 0xff;
            return (integer, BigInteger.Pow(10, scale));
        }

        #endregion
    }
}
