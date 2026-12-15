using System;

namespace CoordNet
{
    /// <summary>Форматирование длин и координат (порт vl:fmt-length / vl:fmt-coord).</summary>
    public static class Formatting
    {
        /// <summary>Длина с двумя знаками: "12.34". Порт vl:fmt-length.</summary>
        public static string FormatLength(double val)
        {
            var absVal = Math.Abs(val);
            var intPart = (long)absVal;
            // порт (fix (+ 0.5 (* (- abs int) 100)))
            var fracPart = (long)Math.Floor((absVal - intPart) * 100.0 + 0.5);
            if (fracPart >= 100)
            {
                intPart += 1;
                fracPart = 0;
            }
            var fracStr = fracPart < 10 ? "0" + fracPart : fracPart.ToString();
            return intPart + "." + fracStr;
        }

        /// <summary>Координата со знаком: "+12.34" / "-12.34". Порт vl:fmt-coord.</summary>
        public static string FormatCoord(double val)
        {
            return (val < 0 ? "-" : "+") + FormatLength(val);
        }
    }
}
