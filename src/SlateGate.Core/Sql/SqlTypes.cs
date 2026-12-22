using System;

namespace SlateGate.Core.Sql
{
    public enum TypeFamily { Unknown, Number, Text, Date, Guid, Binary, Bit, Xml }

    public static class SqlTypes
    {
        /// <summary>Groups data types that are normally compared with each other. Accepts "decimal(10,2)" as well as "decimal".</summary>
        public static TypeFamily Family(string dataType)
        {
            if (string.IsNullOrEmpty(dataType)) return TypeFamily.Unknown;
            int p = dataType.IndexOf('(');
            switch ((p >= 0 ? dataType.Substring(0, p) : dataType).Trim().ToLowerInvariant())
            {
                case "tinyint": case "smallint": case "int": case "bigint": case "decimal": case "numeric":
                case "float": case "real": case "money": case "smallmoney": return TypeFamily.Number;
                case "char": case "varchar": case "nchar": case "nvarchar": case "text": case "ntext": case "sysname": return TypeFamily.Text;
                case "date": case "datetime": case "datetime2": case "smalldatetime": case "datetimeoffset": case "time": return TypeFamily.Date;
                case "uniqueidentifier": return TypeFamily.Guid;
                case "binary": case "varbinary": case "timestamp": case "rowversion": case "image": return TypeFamily.Binary;
                case "bit": return TypeFamily.Bit;
                case "xml": return TypeFamily.Xml;
                default: return TypeFamily.Unknown;
            }
        }
    }
}
