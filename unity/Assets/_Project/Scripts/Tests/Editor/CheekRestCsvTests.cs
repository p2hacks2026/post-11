using System.Globalization;
using System.Numerics;
using NUnit.Framework;

namespace KomariAR.Tests.Editor
{
    public sealed class CheekRestCsvTests
    {
        [Test]
        public void RowHasSameNumberOfColumnsAsHeader()
        {
            var row = CheekRestCsv.FormatRow(SampleFrame());
            Assert.That(row.Split(',').Length, Is.EqualTo(CheekRestCsv.ColumnCount));
            Assert.That(CheekRestCsv.ColumnCount, Is.EqualTo(81));
        }

        [Test]
        public void ValuesLineUpWithHeaderNames()
        {
            var row = Columns(CheekRestCsv.FormatRow(SampleFrame()));

            Assert.That(row["time"], Is.EqualTo("12.3"));
            Assert.That(row["marker"], Is.EqualTo("4"));
            Assert.That(row["test_mode"], Is.EqualTo("1"));
            Assert.That(row["consult_state"], Is.EqualTo("Idle"));
            Assert.That(row["head_y"], Is.EqualTo("1.2"));
            Assert.That(row["l_usable"], Is.EqualTo("1"));
            Assert.That(row["l_lost_seconds"], Is.EqualTo("0.014"));
            Assert.That(row["l_palm_x"], Is.EqualTo("-0.08"));
            Assert.That(row["l_zone"], Is.EqualTo("Cheek"));
            Assert.That(row["l_hand_spread"], Is.EqualTo("NaN"));
            Assert.That(row["r_tracked"], Is.EqualTo("0"));
            Assert.That(row["fired"], Is.EqualTo("Left"));
            Assert.That(row["outcome"], Is.EqualTo("test"));
        }

        [Test]
        public void FloatsRoundTripExactly()
        {
            var frame = SampleFrame();
            frame.Left.Sample.Palm = new Vector3(0.1f / 3f, -1f / 7f, 0.123456789f);
            var row = Columns(CheekRestCsv.FormatRow(frame));

            Assert.That(float.Parse(row["l_palm_x"], CultureInfo.InvariantCulture), Is.EqualTo(0.1f / 3f));
            Assert.That(float.Parse(row["l_palm_y"], CultureInfo.InvariantCulture), Is.EqualTo(-1f / 7f));
            Assert.That(float.Parse(row["l_palm_z"], CultureInfo.InvariantCulture), Is.EqualTo(0.123456789f));
        }

        private static System.Collections.Generic.Dictionary<string, string> Columns(string row)
        {
            var names = CheekRestCsv.Header.Split(',');
            var values = row.Split(',');
            var map = new System.Collections.Generic.Dictionary<string, string>();
            for (int i = 0; i < names.Length; i++)
                map[names[i]] = values[i];
            return map;
        }

        private static CheekRestFrame SampleFrame()
        {
            return new CheekRestFrame
            {
                Time = 12.3,
                Marker = 4,
                TestMode = true,
                ConsultState = "Idle",
                Consent = true,
                Head = new HeadPose(new Vector3(0f, 1.2f, 0f), Quaternion.Identity),
                Left = new CheekRestHandFrame
                {
                    HandTracked = true,
                    ValidJoints = 26,
                    Sample = new HandSample
                    {
                        IsTracked = true,
                        Wrist = new Vector3(-0.08f, 1.08f, 0.01f),
                        Palm = new Vector3(-0.08f, 1.13f, 0.01f),
                        LostSeconds = 0.014f,
                    },
                    PalmRotation = Quaternion.Identity,
                    Status = new CheekRestHandStatus
                    {
                        IsTracked = true,
                        Zone = CheekRestZoneKind.Cheek,
                        HandSpread = float.NaN,
                        HeadSpread = float.NaN,
                    },
                },
                Right = new CheekRestHandFrame { PalmRotation = Quaternion.Identity },
                Fired = CheekRestHand.Left,
                Outcome = "test",
            };
        }
    }
}
