using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace KomariAR
{
    /// <summary>片手の 1 回分の記録。</summary>
    public struct CheekRestHandFrame
    {
        /// <summary>XR Hands が手を追跡しているか。</summary>
        public bool HandTracked;
        /// <summary>位置が取れた関節の数（0〜26）。</summary>
        public int ValidJoints;
        /// <summary>判定に渡した値（手首と手のひら）。取れなかった位置は NaN。</summary>
        public HandSample Sample;
        public Quaternion PalmRotation;
        public Vector3 IndexBase;
        public Vector3 MiddleBase;
        public Vector3 RingBase;
        public Vector3 LittleBase;
        public CheekRestHandStatus Status;
    }

    /// <summary>判定 1 回分の記録。CSV の 1 行になる。</summary>
    public struct CheekRestFrame
    {
        public double Time;
        public int Marker;
        public bool TestMode;
        public string ConsultState;
        public bool Consent;
        public HeadPose Head;
        public CheekRestHandFrame Left;
        public CheekRestHandFrame Right;
        public CheekRestHand Fired;
        /// <summary>反応したときの結果（test / opened / not_idle / no_consent / cooldown / no_controller）。反応していなければ空。</summary>
        public string Outcome;
        public double CooldownRemaining;
    }

    /// <summary>頬杖の記録を CSV にする。数値はあとで同じ値に読み戻せる形で書く。</summary>
    public static class CheekRestCsv
    {
        static readonly string[] s_HandColumns =
        {
            "tracked", "valid_joints", "usable", "lost_seconds",
            "wrist_x", "wrist_y", "wrist_z",
            "palm_x", "palm_y", "palm_z",
            "palm_qx", "palm_qy", "palm_qz", "palm_qw",
            "index_x", "index_y", "index_z",
            "middle_x", "middle_y", "middle_z",
            "ring_x", "ring_y", "ring_z",
            "little_x", "little_y", "little_z",
            "zone", "wrist_below", "hand_spread", "head_spread", "still", "hold", "latched",
        };

        public static readonly string Header = BuildHeader();

        public static int ColumnCount => Header.Split(',').Length;

        static string BuildHeader()
        {
            var columns = new List<string>
            {
                "time", "marker", "test_mode", "consult_state", "consent",
                "head_x", "head_y", "head_z", "head_qx", "head_qy", "head_qz", "head_qw",
            };
            foreach (var c in s_HandColumns) columns.Add("l_" + c);
            foreach (var c in s_HandColumns) columns.Add("r_" + c);
            columns.Add("fired");
            columns.Add("outcome");
            columns.Add("cooldown");
            return string.Join(",", columns);
        }

        public static string FormatRow(in CheekRestFrame f)
        {
            var sb = new StringBuilder(1024);
            Append(sb, f.Time);
            Append(sb, f.Marker);
            Append(sb, f.TestMode);
            Append(sb, f.ConsultState ?? string.Empty);
            Append(sb, f.Consent);
            Append(sb, f.Head.Position);
            Append(sb, f.Head.Rotation);
            AppendHand(sb, f.Left);
            AppendHand(sb, f.Right);
            Append(sb, f.Fired.ToString());
            Append(sb, f.Outcome ?? string.Empty);
            Append(sb, f.CooldownRemaining);
            sb.Length--; // 最後の区切りを消す
            return sb.ToString();
        }

        static void AppendHand(StringBuilder sb, in CheekRestHandFrame h)
        {
            Append(sb, h.HandTracked);
            Append(sb, h.ValidJoints);
            Append(sb, h.Sample.IsTracked);
            Append(sb, h.Sample.LostSeconds);
            Append(sb, h.Sample.Wrist);
            Append(sb, h.Sample.Palm);
            Append(sb, h.PalmRotation);
            Append(sb, h.IndexBase);
            Append(sb, h.MiddleBase);
            Append(sb, h.RingBase);
            Append(sb, h.LittleBase);
            Append(sb, h.Status.Zone.ToString());
            Append(sb, h.Status.WristBelowPalm);
            Append(sb, h.Status.HandSpread);
            Append(sb, h.Status.HeadSpread);
            Append(sb, h.Status.IsStill);
            Append(sb, h.Status.HoldSeconds);
            Append(sb, h.Status.Latched);
        }

        static void Append(StringBuilder sb, string value) => sb.Append(value).Append(',');
        static void Append(StringBuilder sb, bool value) => sb.Append(value ? '1' : '0').Append(',');
        static void Append(StringBuilder sb, int value) => sb.Append(value.ToString(CultureInfo.InvariantCulture)).Append(',');
        static void Append(StringBuilder sb, float value) => sb.Append(value.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        static void Append(StringBuilder sb, double value) => sb.Append(value.ToString("R", CultureInfo.InvariantCulture)).Append(',');

        static void Append(StringBuilder sb, Vector3 v)
        {
            Append(sb, v.X);
            Append(sb, v.Y);
            Append(sb, v.Z);
        }

        static void Append(StringBuilder sb, Quaternion q)
        {
            Append(sb, q.X);
            Append(sb, q.Y);
            Append(sb, q.Z);
            Append(sb, q.W);
        }
    }
}
