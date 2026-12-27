using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("MP3 Title Sorter")]
[assembly: AssemblyDescription("Порядок аудиокниг в VLC: заголовок MP3 и имя файла")]
[assembly: AssemblyProduct("MP3 Title Sorter")]
[assembly: AssemblyCopyright("Copyright © 2026 MP3 Title Sorter contributors")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
[assembly: AssemblyInformationalVersion("2.0.0")]

namespace Mp3TitleSorter
{
    internal sealed class TagInfo
    {
        public int Version;
        public long TotalSize;
        public string Title = "";
        public bool HasTitle;
        public List<byte[]> Frames = new List<byte[]>();
    }

    internal static class Id3
    {
        static readonly Encoding Cp1251 = Encoding.GetEncoding(1251);

        static readonly Dictionary<string, string> V22Map = new Dictionary<string, string>
        {
            {"TT1","TIT1"},{"TT2","TIT2"},{"TT3","TIT3"},{"TP1","TPE1"},{"TP2","TPE2"},{"TP3","TPE3"},{"TP4","TPE4"},
            {"TAL","TALB"},{"TYE","TYER"},{"TRK","TRCK"},{"TCO","TCON"},{"COM","COMM"},{"TXX","TXXX"},{"TCM","TCOM"},
            {"TCR","TCOP"},{"TEN","TENC"},{"TSS","TSSE"},{"TBP","TBPM"},{"TDA","TDAT"},{"TIM","TIME"},{"TOR","TORY"},
            {"TDY","TDLY"},{"TLA","TLAN"},{"TLE","TLEN"},{"TSI","TSIZ"},{"TRC","TSRC"},{"TPA","TPOS"},{"TOT","TOAL"},
            {"TOA","TOPE"},{"TOL","TOLY"},{"TPB","TPUB"},{"TOF","TOFN"},{"TKE","TKEY"},{"TXT","TEXT"},{"TMT","TMT"}
        };

        static bool IsSyncSafe(byte[] b, int o)
        {
            return ((b[o] | b[o + 1] | b[o + 2] | b[o + 3]) & 0x80) == 0;
        }

        static int SyncSafe(byte[] b, int o)
        {
            return ((b[o] & 0x7F) << 21) | ((b[o + 1] & 0x7F) << 14) | ((b[o + 2] & 0x7F) << 7) | (b[o + 3] & 0x7F);
        }

        static int BE32(byte[] b, int o)
        {
            return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        }

        static void ReadFull(Stream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) throw new EndOfStreamException("Файл неожиданно закончился.");
                got += n;
            }
        }

        static byte[] DeUnsync(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream(data.Length))
            {
                for (int i = 0; i < data.Length; i++)
                {
                    byte b = data[i];
                    ms.WriteByte(b);
                    if (b == 0xFF && i + 1 < data.Length && data[i + 1] == 0x00) i++;
                }
                return ms.ToArray();
            }
        }

        static bool IsValidId(string id)
        {
            if (id.Length != 4) return false;
            foreach (char c in id)
                if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))) return false;
            return true;
        }

        static string DecodeText(byte enc, byte[] data, int offset, int len)
        {
            if (len <= 0) return "";
            if (enc == 0)
            {
                int end = offset;
                int max = offset + len;
                while (end < max && data[end] != 0) end++;
                int n = end - offset;
                if (n <= 0) return "";
                bool high = false;
                for (int k = offset; k < end; k++) if (data[k] >= 0x80) { high = true; break; }
                return (high ? Cp1251 : Encoding.ASCII).GetString(data, offset, n);
            }
            if (enc == 1)
            {
                bool big = false;
                int start = offset;
                int max = offset + len;
                if (len >= 2 && data[start] == 0xFF && data[start + 1] == 0xFE) start += 2;
                else if (len >= 2 && data[start] == 0xFE && data[start + 1] == 0xFF) { big = true; start += 2; }
                int end = start;
                while (end + 1 < max)
                {
                    if (data[end] == 0 && data[end + 1] == 0) break;
                    end += 2;
                }
                int n = end - start;
                if (n <= 0) return "";
                return (big ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(data, start, n);
            }
            if (enc == 2)
            {
                int end = offset;
                int max = offset + len;
                while (end + 1 < max)
                {
                    if (data[end] == 0 && data[end + 1] == 0) break;
                    end += 2;
                }
                int n = end - offset;
                if (n <= 0) return "";
                return Encoding.BigEndianUnicode.GetString(data, offset, n);
            }
            if (enc == 3)
            {
                int end = offset;
                int max = offset + len;
                while (end < max && data[end] != 0) end++;
                int n = end - offset;
                if (n <= 0) return "";
                return Encoding.UTF8.GetString(data, offset, n);
            }
            return "";
        }

        static string DecodeTextFrame(int major, byte[] frame)
        {
            int off = 10;
            int fmt = frame[9];
            if (major == 3)
            {
                if ((fmt & 0x80) != 0 || (fmt & 0x40) != 0) return "";
                if ((fmt & 0x20) != 0) off += 1;
            }
            else
            {
                if ((fmt & 0x08) != 0 || (fmt & 0x04) != 0) return "";
                if ((fmt & 0x40) != 0) off += 1;
                if ((fmt & 0x01) != 0) off += 4;
            }
            if (off >= frame.Length) return "";
            byte enc = frame[off];
            string s = DecodeText(enc, frame, off + 1, frame.Length - off - 1);
            return s.Trim('\0', ' ', '\t', '\r', '\n');
        }

        static void ParseV23V24(byte[] body, int major, int flags, bool unsync, TagInfo info)
        {
            int pos = 0;
            if ((flags & 0x40) != 0 && body.Length >= 4)
            {
                if (major == 3) pos = 4 + BE32(body, 0);
                else pos = IsSyncSafe(body, 0) ? SyncSafe(body, 0) : BE32(body, 0);
                if (pos < 0 || pos > body.Length) throw new InvalidDataException("Повреждён расширенный заголовок ID3v2.");
            }
            while (pos + 10 <= body.Length)
            {
                if (body[pos] == 0) break;
                string id = Encoding.ASCII.GetString(body, pos, 4);
                if (!IsValidId(id)) break;
                int size;
                if (major == 4)
                {
                    int ss = SyncSafe(body, pos + 4);
                    int be = BE32(body, pos + 4);
                    int s1 = IsSyncSafe(body, pos + 4) ? ss : be;
                    if (s1 < 0 || (long)pos + 10 + s1 > body.Length)
                    {
                        if (be >= 0 && (long)pos + 10 + be <= body.Length) size = be;
                        else break;
                    }
                    else size = s1;
                }
                else size = BE32(body, pos + 4);
                if (size < 0 || (long)pos + 10 + size > body.Length) break;
                int len = 10 + size;
                byte[] frame = new byte[len];
                Buffer.BlockCopy(body, pos, frame, 0, len);
                if (major == 4 && unsync) frame[9] = (byte)(frame[9] & ~0x02);
                if (id == "TIT2")
                {
                    if (!info.HasTitle)
                    {
                        info.Title = DecodeTextFrame(major, frame);
                        info.HasTitle = true;
                    }
                }
                else info.Frames.Add(frame);
                pos += len;
            }
        }

        static void ParseV22(byte[] body, TagInfo info)
        {
            int pos = 0;
            while (pos + 6 <= body.Length)
            {
                if (body[pos] == 0) break;
                string id = Encoding.ASCII.GetString(body, pos, 3);
                bool ok = id.Length == 3;
                foreach (char c in id) if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))) { ok = false; break; }
                if (!ok) break;
                int size = (body[pos + 3] << 16) | (body[pos + 4] << 8) | body[pos + 5];
                if (size < 0 || (long)pos + 6 + size > body.Length) break;
                if (id == "TT2")
                {
                    if (size > 0 && !info.HasTitle)
                    {
                        string s = DecodeText(body[pos + 6], body, pos + 7, size - 1);
                        info.Title = s.Trim('\0', ' ', '\t', '\r', '\n');
                        info.HasTitle = true;
                    }
                }
                else
                {
                    string id4;
                    if (V22Map.TryGetValue(id, out id4) && id4.Length == 4 && id4 != "TMT")
                    {
                        byte[] f = new byte[10 + size];
                        byte[] idb = Encoding.ASCII.GetBytes(id4);
                        Buffer.BlockCopy(idb, 0, f, 0, 4);
                        f[4] = (byte)((size >> 24) & 0xFF);
                        f[5] = (byte)((size >> 16) & 0xFF);
                        f[6] = (byte)((size >> 8) & 0xFF);
                        f[7] = (byte)(size & 0xFF);
                        Buffer.BlockCopy(body, pos + 6, f, 10, size);
                        info.Frames.Add(f);
                    }
                }
                pos += 6 + size;
            }
        }
        public static TagInfo ReadTag(string path)
        {
            TagInfo info = new TagInfo();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (fs.Length == 0) throw new InvalidDataException("Пустой файл.");
                if (fs.Length < 10) return info;
                byte[] hdr = new byte[10];
                ReadFull(fs, hdr, 10);
                if (hdr[0] != (byte)'I' || hdr[1] != (byte)'D' || hdr[2] != (byte)'3') return info;
                int major = hdr[3];
                if (major < 2 || major > 4) throw new InvalidDataException("Неподдерживаемая версия ID3v2." + major + ".");
                if (!IsSyncSafe(hdr, 6)) throw new InvalidDataException("Повреждён заголовок ID3v2.");
                long bodyLen = SyncSafe(hdr, 6);
                if (bodyLen > 128L * 1024 * 1024) throw new InvalidDataException("Слишком большой тег ID3v2.");
                int flags = hdr[5];
                bool footer = major == 4 && (flags & 0x10) != 0;
                long total = 10 + bodyLen + (footer ? 10 : 0);
                if (total > fs.Length) throw new InvalidDataException("Тег ID3v2 обрезан.");
                byte[] body = new byte[(int)bodyLen];
                if (bodyLen > 0) ReadFull(fs, body, (int)bodyLen);
                info.TotalSize = total;
                info.Version = major == 4 ? 4 : 3;
                bool unsync = (flags & 0x80) != 0;
                if (unsync) body = DeUnsync(body);
                if (major == 2) ParseV22(body, info);
                else ParseV23V24(body, major, flags, unsync, info);
            }
            return info;
        }

        static void WriteSyncSafe(byte[] b, int o, int v)
        {
            b[o] = (byte)((v >> 21) & 0x7F);
            b[o + 1] = (byte)((v >> 14) & 0x7F);
            b[o + 2] = (byte)((v >> 7) & 0x7F);
            b[o + 3] = (byte)(v & 0x7F);
        }

        static void WriteBE32(byte[] b, int o, int v)
        {
            b[o] = (byte)((v >> 24) & 0xFF);
            b[o + 1] = (byte)((v >> 16) & 0xFF);
            b[o + 2] = (byte)((v >> 8) & 0xFF);
            b[o + 3] = (byte)(v & 0xFF);
        }

        static byte[] BuildTextFrame(int version, string id, string text)
        {
            byte[] textBytes = Encoding.Unicode.GetBytes(text ?? "");
            int payloadLen = 1 + 2 + textBytes.Length;
            byte[] frame = new byte[10 + payloadLen];
            byte[] idb = Encoding.ASCII.GetBytes(id);
            Buffer.BlockCopy(idb, 0, frame, 0, 4);
            if (version == 4) WriteSyncSafe(frame, 4, payloadLen);
            else WriteBE32(frame, 4, payloadLen);
            frame[10] = 1;
            frame[11] = 0xFF;
            frame[12] = 0xFE;
            Buffer.BlockCopy(textBytes, 0, frame, 13, textBytes.Length);
            return frame;
        }

        static byte[] BuildTag(int version, List<byte[]> frames, string title)
        {
            byte[] tf = BuildTextFrame(version, "TIT2", title);
            long bodyLen = tf.Length;
            foreach (byte[] f in frames) bodyLen += f.Length;
            if (bodyLen > 0x0FFFFFFF) throw new InvalidDataException("Размер тега превышает допустимый для ID3v2.");
            byte[] res = new byte[10 + (int)bodyLen];
            res[0] = (byte)'I'; res[1] = (byte)'D'; res[2] = (byte)'3';
            res[3] = (byte)version;
            WriteSyncSafe(res, 6, (int)bodyLen);
            Buffer.BlockCopy(tf, 0, res, 10, tf.Length);
            int pos = 10 + tf.Length;
            foreach (byte[] f in frames)
            {
                Buffer.BlockCopy(f, 0, res, pos, f.Length);
                pos += f.Length;
            }
            return res;
        }

        public static string UpdateTitle(string path, string newTitle, bool makeBackup)
        {
            TagInfo info = ReadTag(path);
            int outVersion = info.Version == 4 ? 4 : 3;
            byte[] tag = BuildTag(outVersion, info.Frames, newTitle);
            long skip = info.Version == 0 ? 0 : info.TotalSize;
            string dir = Path.GetDirectoryName(path);
            string tmp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                using (FileStream fin = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (FileStream fout = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fout.Write(tag, 0, tag.Length);
                    if (skip > 0) fin.Seek(skip, SeekOrigin.Begin);
                    fin.CopyTo(fout, 131072);
                    fout.Flush();
                }
                string backupPath = null;
                if (makeBackup)
                {
                    backupPath = path + ".bak";
                    if (File.Exists(backupPath)) File.Delete(backupPath);
                }
                File.Replace(tmp, path, backupPath, true);
                tmp = null;
            }
            finally
            {
                if (tmp != null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
            return ReadTag(path).Title;
        }
    }

    internal sealed class FileEntry
    {
        public string Path;
        public string FileName;
        public string OldTitle = "";
        public string NewTitle = "";
        public string NewFileName = "";
        public bool Changed;
        public bool LoadError;
        public string Status = "";
        public string Error;
    }

    internal sealed class NaturalComparer : IComparer<string>
    {
        public int Compare(string a, string b)
        {
            if (a == null) return b == null ? 0 : -1;
            if (b == null) return 1;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                char ca = a[i], cb = b[j];
                if (char.IsDigit(ca) && char.IsDigit(cb))
                {
                    int si = i; while (i < a.Length && char.IsDigit(a[i])) i++;
                    int sj = j; while (j < b.Length && char.IsDigit(b[j])) j++;
                    int zi = si; while (zi < i - 1 && a[zi] == '0') zi++;
                    int zj = sj; while (zj < j - 1 && b[zj] == '0') zj++;
                    int la = i - zi, lb = j - zj;
                    if (la != lb) return la.CompareTo(lb);
                    int cmp = string.CompareOrdinal(a, zi, b, zj, la);
                    if (cmp != 0) return cmp;
                    int t = (i - si).CompareTo(j - sj);
                    if (t != 0) return t;
                }
                else
                {
                    char ua = char.ToUpperInvariant(ca), ub = char.ToUpperInvariant(cb);
                    if (ua != ub) return ua.CompareTo(ub);
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }

    internal sealed class MainForm : Form
    {
        const string AppTitle = "MP3 Title Sorter — порядок аудиокниг в VLC";
        readonly Color Accent = Color.FromArgb(37, 99, 235);

        Panel topPanel;
        GroupBox grpSettings;
        Label lblDirection, lblSource, lblFrom, lblDigits, lblNumberHint, lblSep, lblSepHint;
        RadioButton rbDirToTag, rbDirToFile, rbSourcePrimary, rbNumber;
        NumericUpDown numStart, numDigits;
        TextBox txtSep;
        CheckBox cbReplace, cbSkip, cbBackup, cbRecursive;
        Button btnAddFiles, btnAddFolder, btnRemove, btnClear, btnUp, btnDown, btnApply;
        ListView lv;
        Label lblDropHint, lblSummary, lblMessage;
        readonly List<FileEntry> entries = new List<FileEntry>();
        bool applying;
        bool dragActive;

        public MainForm()
        {
            Text = AppTitle;
            ClientSize = new Size(1140, 760);
            MinimumSize = new Size(1000, 650);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = Color.FromArgb(245, 247, 250);
            AllowDrop = true;
            BuildUi();
            AttachDrop(this);
            AttachDrop(lv);
            AttachDrop(lblDropHint);
            UpdateNumberControls();
            UpdateDirectionUi();
            RefreshPreviews(true);
            FormClosing += OnFormClosing;
        }

        void BuildUi()
        {
            topPanel = new Panel();
            topPanel.Location = new Point(0, 0);
            topPanel.Size = new Size(ClientSize.Width, 222);
            topPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            topPanel.BackColor = BackColor;

            grpSettings = new GroupBox();
            grpSettings.Text = "Настройки";
            grpSettings.Location = new Point(12, 10);
            grpSettings.Size = new Size(1116, 164);
            grpSettings.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            grpSettings.BackColor = Color.White;

            lblDirection = MakeLabel("Направление:", 14, 28);
            rbDirToTag = new RadioButton();
            rbDirToTag.Text = "записать в заголовок MP3";
            rbDirToTag.AutoSize = true;
            rbDirToTag.Location = new Point(10, 5);
            rbDirToTag.Checked = true;
            rbDirToFile = new RadioButton();
            rbDirToFile.Text = "переименовать файлы по заголовку";
            rbDirToFile.AutoSize = true;
            rbDirToFile.Location = new Point(238, 5);
            Panel panelDir = new Panel();
            panelDir.Location = new Point(112, 20);
            panelDir.Size = new Size(560, 30);
            panelDir.BackColor = Color.White;
            panelDir.Controls.Add(rbDirToTag);
            panelDir.Controls.Add(rbDirToFile);

            lblSource = MakeLabel("Брать:", 14, 62);
            rbSourcePrimary = new RadioButton();
            rbSourcePrimary.Text = "имя файла (без .mp3)";
            rbSourcePrimary.AutoSize = true;
            rbSourcePrimary.Location = new Point(8, 5);
            rbSourcePrimary.Checked = true;
            rbNumber = new RadioButton();
            rbNumber.Text = "порядковый номер";
            rbNumber.AutoSize = true;
            rbNumber.Location = new Point(228, 5);
            Panel panelSource = new Panel();
            panelSource.Location = new Point(72, 54);
            panelSource.Size = new Size(390, 30);
            panelSource.BackColor = Color.White;
            panelSource.Controls.Add(rbSourcePrimary);
            panelSource.Controls.Add(rbNumber);

            lblFrom = MakeLabel("начиная с:", 472, 62);
            numStart = new NumericUpDown();
            numStart.Location = new Point(550, 57);
            numStart.Size = new Size(60, 26);
            numStart.Minimum = 1;
            numStart.Maximum = 999999;
            numStart.Value = 1;

            lblDigits = MakeLabel("знаков:", 622, 62);
            numDigits = new NumericUpDown();
            numDigits.Location = new Point(682, 57);
            numDigits.Size = new Size(50, 26);
            numDigits.Minimum = 1;
            numDigits.Maximum = 6;
            numDigits.Value = 2;
            lblNumberHint = MakeLabel("", 744, 62);
            lblNumberHint.ForeColor = Color.FromArgb(100, 110, 125);

            lblSep = MakeLabel("Разделитель:", 14, 98);
            txtSep = new TextBox();
            txtSep.Location = new Point(112, 94);
            txtSep.Size = new Size(64, 26);
            txtSep.Text = " - ";
            txtSep.MaxLength = 16;
            lblSepHint = MakeLabel("между префиксом и старым заголовком", 188, 98);
            lblSepHint.ForeColor = Color.FromArgb(100, 110, 125);

            cbReplace = new CheckBox();
            cbReplace.Text = "Заменить заголовок полностью (без старого заголовка)";
            cbReplace.AutoSize = true;
            cbReplace.Location = new Point(500, 95);

            cbSkip = new CheckBox();
            cbSkip.Text = "Пропускать файлы, где значение уже начинается с префикса";
            cbSkip.AutoSize = true;
            cbSkip.Location = new Point(14, 130);
            cbSkip.Checked = true;

            cbBackup = new CheckBox();
            cbBackup.Text = "Сохранять резервную копию (.bak)";
            cbBackup.AutoSize = true;
            cbBackup.Location = new Point(500, 130);

            cbRecursive = new CheckBox();
            cbRecursive.Text = "Добавлять MP3 из подпапок";
            cbRecursive.AutoSize = true;
            cbRecursive.Location = new Point(850, 130);

            grpSettings.Controls.AddRange(new Control[] { lblDirection, panelDir, lblSource, panelSource,
                lblFrom, numStart, lblDigits, numDigits, lblNumberHint, lblSep, txtSep, lblSepHint, cbReplace, cbSkip, cbBackup, cbRecursive });

            btnAddFiles = MakeButton("Добавить файлы…", 12, 182, 150, 32);
            btnAddFolder = MakeButton("Добавить папку…", 168, 182, 150, 32);
            btnRemove = MakeButton("Удалить выбранные", 324, 182, 150, 32);
            btnClear = MakeButton("Очистить", 480, 182, 110, 32);
            btnUp = MakeButton("Вверх", 596, 182, 74, 32);
            btnDown = MakeButton("Вниз", 676, 182, 74, 32);

            topPanel.Controls.Add(grpSettings);
            topPanel.Controls.AddRange(new Control[] { btnAddFiles, btnAddFolder, btnRemove, btnClear, btnUp, btnDown });

            lv = new ListView();
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.HideSelection = false;
            lv.MultiSelect = true;
            lv.GridLines = false;
            lv.BorderStyle = BorderStyle.FixedSingle;
            lv.BackColor = Color.White;
            lv.Location = new Point(12, 230);
            lv.Size = new Size(1116, 466);
            lv.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lv.ShowItemToolTips = true;
            lv.Columns.Add("№", 46);
            lv.Columns.Add("Файл", 275);
            lv.Columns.Add("Текущий заголовок", 290);
            lv.Columns.Add("Новый заголовок", 300);
            lv.Columns.Add("Статус", 170);
            SetDoubleBuffered(lv);

            lblDropHint = new Label();
            lblDropHint.Location = new Point(12, 230);
            lblDropHint.Size = new Size(1116, 466);
            lblDropHint.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lblDropHint.BackColor = Color.White;
            lblDropHint.ForeColor = Color.FromArgb(130, 140, 155);
            lblDropHint.TextAlign = ContentAlignment.MiddleCenter;
            lblDropHint.Font = new Font("Segoe UI", 12F, FontStyle.Regular, GraphicsUnit.Point);
            lblDropHint.Text = "Перетащите сюда MP3-файлы или папки\r\nили нажмите «Добавить файлы…»";

            lblSummary = new Label();
            lblSummary.AutoSize = true;
            lblSummary.Location = new Point(12, 712);
            lblSummary.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            lblSummary.ForeColor = Color.FromArgb(60, 70, 85);

            lblMessage = new Label();
            lblMessage.Location = new Point(12, 734);
            lblMessage.Size = new Size(860, 20);
            lblMessage.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            lblMessage.AutoEllipsis = true;
            lblMessage.ForeColor = Color.FromArgb(100, 110, 125);

            btnApply = new Button();
            btnApply.Text = "Применить к файлам";
            btnApply.Location = new Point(918, 704);
            btnApply.Size = new Size(210, 42);
            btnApply.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnApply.FlatStyle = FlatStyle.Flat;
            btnApply.FlatAppearance.BorderSize = 0;
            btnApply.BackColor = Accent;
            btnApply.ForeColor = Color.White;
            btnApply.Font = new Font("Segoe UI", 10F, FontStyle.Bold, GraphicsUnit.Point);
            btnApply.Cursor = Cursors.Hand;

            Controls.Add(topPanel);
            Controls.Add(lv);
            Controls.Add(lblDropHint);
            Controls.Add(lblSummary);
            Controls.Add(lblMessage);
            Controls.Add(btnApply);
            Controls.SetChildIndex(lblDropHint, 0);
            Shown += delegate { if (lblDropHint.Visible) lblDropHint.BringToFront(); };

            rbDirToTag.CheckedChanged += delegate { UpdateDirectionUi(); RefreshPreviews(true); };
            rbDirToFile.CheckedChanged += delegate { UpdateDirectionUi(); RefreshPreviews(true); };
            rbSourcePrimary.CheckedChanged += delegate { RefreshPreviews(true); };
            rbNumber.CheckedChanged += delegate { UpdateNumberControls(); RefreshPreviews(true); };
            numStart.ValueChanged += delegate { UpdateNumberHint(); RefreshPreviews(true); };
            numDigits.ValueChanged += delegate { UpdateNumberHint(); RefreshPreviews(true); };
            txtSep.TextChanged += delegate { RefreshPreviews(true); };
            cbReplace.CheckedChanged += delegate { RefreshPreviews(true); };
            cbSkip.CheckedChanged += delegate { RefreshPreviews(true); };

            btnAddFiles.Click += delegate { ChooseFiles(); };
            btnAddFolder.Click += delegate { ChooseFolder(); };
            btnRemove.Click += delegate { RemoveSelected(); };
            btnClear.Click += delegate { ClearList(); };
            btnUp.Click += delegate { MoveSelected(-1); };
            btnDown.Click += delegate { MoveSelected(1); };
            btnApply.Click += delegate { ApplyChanges(); };

            lv.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete) { RemoveSelected(); e.Handled = true; }
            };
        }

        static Label MakeLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Location = new Point(x, y);
            l.BackColor = Color.Transparent;
            return l;
        }

        static Button MakeButton(string text, int x, int y, int w, int h)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            b.BackColor = Color.White;
            b.UseVisualStyleBackColor = false;
            b.Cursor = Cursors.Hand;
            return b;
        }

        static void SetDoubleBuffered(Control c)
        {
            try
            {
                PropertyInfo p = typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);
                if (p != null) p.SetValue(c, true, null);
            }
            catch { }
        }
        void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (applying)
            {
                e.Cancel = true;
                MessageBox.Show(this, "Дождитесь завершения обработки файлов.", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        bool IsReverse
        {
            get { return rbDirToFile.Checked; }
        }

        void UpdateDirectionUi()
        {
            bool rev = IsReverse;
            rbSourcePrimary.Text = rev ? "заголовок из тега" : "имя файла (без .mp3)";
            cbReplace.Text = rev ? "Заменить имя файла полностью (без старого имени)" : "Заменить заголовок полностью (без старого заголовка)";
            lblSepHint.Text = rev ? "между префиксом и старым именем файла" : "между префиксом и старым заголовком";
            cbBackup.Enabled = !rev;
            lv.Columns[1].Text = rev ? "Текущее имя файла" : "Файл";
            lv.Columns[2].Text = rev ? "Заголовок в теге" : "Текущий заголовок";
            lv.Columns[3].Text = rev ? "Новое имя файла" : "Новый заголовок";
        }

        void UpdateNumberControls()
        {
            bool on = rbNumber.Checked;
            numStart.Enabled = on;
            numDigits.Enabled = on;
            Color c = on ? SystemColors.ControlText : SystemColors.GrayText;
            lblFrom.ForeColor = c;
            lblDigits.ForeColor = c;
            UpdateNumberHint();
        }

        void UpdateNumberHint()
        {
            int start = (int)numStart.Value;
            int digits = (int)numDigits.Value;
            lblNumberHint.Text = string.Format("→ {0}, {1}, {2}…",
                start.ToString("D" + digits), (start + 1).ToString("D" + digits), (start + 2).ToString("D" + digits));
        }

        void RefreshPreviews(bool resetStatus)
        {
            bool reverse = IsReverse;
            bool numberMode = rbNumber.Checked;
            int start = (int)numStart.Value;
            int digits = (int)numDigits.Value;
            string sep = txtSep.Text ?? "";
            bool skip = cbSkip.Checked;
            bool replace = cbReplace.Checked;

            if (!reverse)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    FileEntry e = entries[i];
                    if (resetStatus) { e.Status = ""; e.Error = null; }
                    e.NewFileName = e.FileName;
                    if (e.LoadError)
                    {
                        e.NewTitle = "";
                        e.Changed = false;
                        e.Status = "Ошибка";
                        continue;
                    }
                    string prefix = numberMode ? (start + i).ToString("D" + digits) : Path.GetFileNameWithoutExtension(e.Path);
                    string oldTitle = e.OldTitle ?? "";
                    bool already = false;
                    if (oldTitle.Length > 0)
                    {
                        if (oldTitle == prefix) already = true;
                        else if (!replace && sep.Length > 0 && oldTitle.StartsWith(prefix + sep, StringComparison.Ordinal)) already = true;
                        else if (!replace && sep.Length == 0 && oldTitle.StartsWith(prefix, StringComparison.Ordinal)) already = true;
                    }
                    string newTitle;
                    if (skip && already) newTitle = oldTitle;
                    else if (replace) newTitle = prefix;
                    else if (oldTitle.Length == 0 || oldTitle == prefix) newTitle = prefix;
                    else newTitle = prefix + sep + oldTitle;
                    e.NewTitle = newTitle;
                    e.Changed = newTitle != oldTitle;
                    if (resetStatus) e.Status = e.Changed ? "Будет изменён" : (already ? "Уже в порядке" : "Без изменений");
                }
            }
            else
            {
                string[] candidates = new string[entries.Count];
                bool[] wantRename = new bool[entries.Count];
                string[] unchangedStatus = new string[entries.Count];
                for (int i = 0; i < entries.Count; i++)
                {
                    FileEntry e = entries[i];
                    if (resetStatus) { e.Status = ""; e.Error = null; }
                    e.NewTitle = e.OldTitle;
                    e.NewFileName = e.FileName;
                    e.Changed = false;
                    if (e.LoadError)
                    {
                        if (resetStatus) e.Status = "Ошибка";
                        continue;
                    }
                    string oldBase = Path.GetFileNameWithoutExtension(e.FileName);
                    string oldTitle = e.OldTitle ?? "";
                    string prefix;
                    if (numberMode) prefix = (start + i).ToString("D" + digits);
                    else
                    {
                        if (oldTitle.Length == 0)
                        {
                            unchangedStatus[i] = "Пустой заголовок";
                            if (resetStatus) e.Status = unchangedStatus[i];
                            continue;
                        }
                        prefix = SanitizeBaseName(oldTitle);
                        if (prefix.Length == 0)
                        {
                            unchangedStatus[i] = "Пустой заголовок";
                            if (resetStatus) e.Status = unchangedStatus[i];
                            continue;
                        }
                    }
                    bool already = false;
                    if (oldBase == prefix) already = true;
                    else if (!replace && sep.Length > 0 && oldBase.StartsWith(prefix + sep, StringComparison.OrdinalIgnoreCase)) already = true;
                    else if (!replace && sep.Length == 0 && oldBase.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) already = true;
                    if (skip && already)
                    {
                        unchangedStatus[i] = "Уже в порядке";
                        if (resetStatus) e.Status = unchangedStatus[i];
                        continue;
                    }
                    string newBase = replace ? prefix : prefix + sep + oldBase;
                    newBase = SanitizeBaseName(newBase);
                    if (newBase.Length == 0) newBase = SanitizeBaseName(oldBase);
                    if (newBase.Length == 0) newBase = "audio";
                    newBase = FitBaseLength(newBase, e);
                    candidates[i] = newBase + Path.GetExtension(e.FileName);
                    wantRename[i] = true;
                }

                Dictionary<string, HashSet<string>> occupied = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, List<string>> leaving = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, bool> dirs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < entries.Count; i++)
                {
                    string dir0 = Path.GetDirectoryName(entries[i].Path);
                    dirs[dir0] = true;
                    if (wantRename[i])
                    {
                        List<string> list;
                        if (!leaving.TryGetValue(dir0, out list)) { list = new List<string>(); leaving[dir0] = list; }
                        list.Add(entries[i].FileName);
                    }
                }
                foreach (string dir in dirs.Keys)
                {
                    HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        foreach (string f in Directory.GetFiles(dir)) set.Add(Path.GetFileName(f));
                    }
                    catch { }
                    for (int i = 0; i < entries.Count; i++)
                        if (string.Equals(Path.GetDirectoryName(entries[i].Path), dir, StringComparison.OrdinalIgnoreCase)) set.Add(entries[i].FileName);
                    List<string> leavingNames;
                    if (leaving.TryGetValue(dir, out leavingNames))
                        foreach (string n in leavingNames) set.Remove(n);
                    occupied[dir] = set;
                }

                for (int i = 0; i < entries.Count; i++)
                {
                    FileEntry e = entries[i];
                    if (e.LoadError) continue;
                    if (!wantRename[i])
                    {
                        if (resetStatus && string.IsNullOrEmpty(e.Status)) e.Status = unchangedStatus[i] ?? "Без изменений";
                        continue;
                    }
                    string dir = Path.GetDirectoryName(e.Path);
                    HashSet<string> occ = occupied[dir];
                    string ext = Path.GetExtension(e.FileName);
                    string baseName = Path.GetFileNameWithoutExtension(candidates[i]);
                    string finalName = baseName + ext;
                    int n = 2;
                    while (occ.Contains(finalName))
                    {
                        string suffix = " (" + n + ")";
                        string b = baseName;
                        int maxBase = MaxBaseLength(dir, ext, suffix.Length);
                        if (b.Length + suffix.Length > maxBase) b = b.Substring(0, Math.Max(1, maxBase - suffix.Length)).TrimEnd(' ', '.');
                        finalName = b + suffix + ext;
                        n++;
                    }
                    occ.Add(finalName);
                    e.NewFileName = finalName;
                    if (finalName == e.FileName)
                    {
                        e.Changed = false;
                        if (resetStatus) e.Status = "Без изменений";
                    }
                    else
                    {
                        e.Changed = true;
                        if (resetStatus) e.Status = "Будет переименован";
                    }
                }
            }
            UpdateSummaryAndRows();
        }

        static string SanitizeBaseName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c < 32 || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    sb.Append('_');
                else
                    sb.Append(c);
            }
            string x = sb.ToString().Trim();
            x = x.TrimEnd('.', ' ');
            if (x.Length == 0) return "";
            if (IsReservedBaseName(x)) x = "_" + x;
            return x;
        }

        static bool IsReservedBaseName(string name)
        {
            string stem = name;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem.Substring(0, dot);
            stem = stem.TrimEnd(' ').ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL") return true;
            if (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] >= '1' && stem[3] <= '9') return true;
            return false;
        }

        static int MaxBaseLength(string dir, string ext, int suffixLen)
        {
            int avail = 200 - suffixLen;
            if (dir != null)
            {
                int pathAvail = 259 - dir.Length - 1 - ext.Length - suffixLen;
                if (pathAvail < avail) avail = pathAvail;
            }
            if (avail < 8) avail = 8;
            return avail;
        }

        static string FitBaseLength(string baseName, FileEntry e)
        {
            string dir = Path.GetDirectoryName(e.Path);
            string ext = Path.GetExtension(e.FileName);
            int max = MaxBaseLength(dir, ext, 0);
            if (baseName.Length <= max) return baseName;
            string t = baseName.Substring(0, max).TrimEnd(' ', '.');
            return t.Length == 0 ? "audio" : t;
        }

        void UpdateSummaryAndRows()
        {
            int willChange = 0, unchanged = 0, loadErrors = 0;
            foreach (FileEntry e in entries)
            {
                if (e.LoadError) loadErrors++;
                else if (e.Changed) willChange++;
                else unchanged++;
            }
            if (lv.Items.Count != entries.Count) RebuildRows();
            else UpdateRows();
            lblSummary.Text = string.Format("Файлов: {0}   ·   к изменению: {1}   ·   без изменений: {2}{3}",
                entries.Count, willChange, unchanged, loadErrors > 0 ? "   ·   ошибок чтения: " + loadErrors : "");
            lblDropHint.Visible = entries.Count == 0;
            if (lblDropHint.Visible) lblDropHint.BringToFront();
        }

        void RebuildRows()
        {
            lv.BeginUpdate();
            try
            {
                lv.Items.Clear();
                for (int i = 0; i < entries.Count; i++)
                {
                    ListViewItem it = new ListViewItem("");
                    it.SubItems.Add("");
                    it.SubItems.Add("");
                    it.SubItems.Add("");
                    it.SubItems.Add("");
                    FillRow(it, i, entries[i]);
                    lv.Items.Add(it);
                }
            }
            finally { lv.EndUpdate(); }
        }

        void UpdateRows()
        {
            for (int i = 0; i < entries.Count && i < lv.Items.Count; i++) FillRow(lv.Items[i], i, entries[i]);
        }

        void FillRow(ListViewItem item, int index, FileEntry e)
        {
            bool reverse = IsReverse;
            while (item.SubItems.Count < 5) item.SubItems.Add("");
            item.Text = (index + 1).ToString();
            item.SubItems[1].Text = e.FileName;
            item.SubItems[2].Text = e.LoadError ? "—" : (string.IsNullOrEmpty(e.OldTitle) ? "(пусто)" : e.OldTitle);
            if (reverse) item.SubItems[3].Text = e.LoadError ? "—" : (string.IsNullOrEmpty(e.NewFileName) ? "—" : e.NewFileName);
            else item.SubItems[3].Text = e.LoadError ? "—" : (string.IsNullOrEmpty(e.NewTitle) ? "(пусто)" : e.NewTitle);
            string st = e.Status ?? "";
            item.SubItems[4].Text = st;
            Color stColor = Color.FromArgb(100, 110, 125);
            if (st.StartsWith("Будет")) stColor = Color.FromArgb(29, 78, 216);
            else if (st.StartsWith("Готово")) stColor = Color.FromArgb(22, 128, 61);
            else if (st.StartsWith("Ошибка")) stColor = Color.FromArgb(185, 28, 28);
            else if (st.StartsWith("Пустой")) stColor = Color.FromArgb(180, 83, 9);
            item.ForeColor = Color.FromArgb(30, 41, 59);
            item.SubItems[2].ForeColor = Color.FromArgb(75, 85, 99);
            item.SubItems[3].ForeColor = Color.FromArgb(15, 23, 42);
            item.SubItems[4].ForeColor = stColor;
            if (!string.IsNullOrEmpty(e.Error)) item.ToolTipText = e.FileName + ": " + e.Error;
            else if (reverse && e.NewFileName != e.FileName) item.ToolTipText = "Будет переименован:\n" + e.FileName + "\n→ " + e.NewFileName;
            else if (!reverse && e.NewTitle != e.OldTitle) item.ToolTipText = "Было: " + (string.IsNullOrEmpty(e.OldTitle) ? "(пусто)" : e.OldTitle) + "\nСтанет: " + e.NewTitle;
            else item.ToolTipText = e.FileName;
        }

        void ChooseFiles()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Выберите MP3-файлы";
                d.Filter = "Аудиофайлы MP3 (*.mp3)|*.mp3|Все файлы (*.*)|*.*";
                d.Multiselect = true;
                if (d.ShowDialog(this) == DialogResult.OK) AddPaths(d.FileNames);
            }
        }

        void ChooseFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Выберите папку с MP3-файлами";
                d.ShowNewFolderButton = false;
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    lblMessage.Text = "Чтение папки…";
                    lblMessage.Refresh();
                    Application.DoEvents();
                    AddPaths(new string[] { d.SelectedPath });
                }
            }
        }

        List<string> CollectMp3(string root, bool recursive)
        {
            List<string> result = new List<string>();
            Stack<string> stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (string f in Directory.GetFiles(dir))
                        if (string.Equals(Path.GetExtension(f), ".mp3", StringComparison.OrdinalIgnoreCase)) result.Add(f);
                    if (recursive)
                        foreach (string sub in Directory.GetDirectories(dir)) stack.Push(sub);
                }
                catch { }
            }
            result.Sort(new NaturalComparer());
            return result;
        }

        void AddPaths(IEnumerable<string> paths)
        {
            List<string> files = new List<string>();
            int skipped = 0;
            foreach (string raw in paths)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                string p = raw.Trim().Trim('"');
                try
                {
                    if (Directory.Exists(p)) files.AddRange(CollectMp3(p, cbRecursive.Checked));
                    else if (File.Exists(p))
                    {
                        if (string.Equals(Path.GetExtension(p), ".mp3", StringComparison.OrdinalIgnoreCase)) files.Add(p);
                        else skipped++;
                    }
                    else skipped++;
                }
                catch { skipped++; }
            }
            files.Sort(new NaturalComparer());
            HashSet<string> known = new HashSet<string>(entries.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
            int added = 0, dup = 0, newErrors = 0;
            UseWaitCursor = true;
            try
            {
                foreach (string f in files)
                {
                    string full;
                    try { full = Path.GetFullPath(f); } catch { skipped++; continue; }
                    if (!known.Add(full)) { dup++; continue; }
                    FileEntry e = new FileEntry();
                    e.Path = full;
                    e.FileName = Path.GetFileName(full);
                    try
                    {
                        TagInfo ti = Id3.ReadTag(full);
                        e.OldTitle = ti.Title ?? "";
                    }
                    catch (Exception ex)
                    {
                        e.LoadError = true;
                        e.Error = ex.Message;
                        e.Status = "Ошибка";
                        newErrors++;
                    }
                    entries.Add(e);
                    added++;
                }
            }
            finally { UseWaitCursor = false; }
            RefreshPreviews(true);
            List<string> parts = new List<string>();
            if (added > 0) parts.Add("Добавлено: " + added);
            if (dup > 0) parts.Add("уже в списке: " + dup);
            if (skipped > 0) parts.Add("пропущено не-MP3: " + skipped);
            if (newErrors > 0) parts.Add("ошибок чтения: " + newErrors);
            lblMessage.Text = parts.Count > 0 ? string.Join("  ·  ", parts.ToArray()) : "Файлы MP3 не найдены.";
        }

        void RemoveSelected()
        {
            if (lv.SelectedIndices.Count == 0) return;
            List<int> idx = new List<int>();
            foreach (int i in lv.SelectedIndices) idx.Add(i);
            idx.Sort();
            idx.Reverse();
            foreach (int i in idx) if (i >= 0 && i < entries.Count) entries.RemoveAt(i);
            RefreshPreviews(true);
            lblMessage.Text = "Удалено из списка: " + idx.Count + ".";
        }

        void ClearList()
        {
            if (entries.Count == 0) return;
            entries.Clear();
            RefreshPreviews(true);
            lblMessage.Text = "";
        }

        void MoveSelected(int dir)
        {
            if (entries.Count == 0 || lv.SelectedIndices.Count == 0) return;
            List<int> idxs = new List<int>();
            foreach (int i in lv.SelectedIndices) idxs.Add(i);
            idxs.Sort();
            List<int> newSel = new List<int>();
            if (dir < 0)
            {
                if (idxs[0] == 0) return;
                foreach (int i in idxs)
                {
                    FileEntry tmp = entries[i - 1];
                    entries[i - 1] = entries[i];
                    entries[i] = tmp;
                    newSel.Add(i - 1);
                }
            }
            else
            {
                if (idxs[idxs.Count - 1] == entries.Count - 1) return;
                for (int k = idxs.Count - 1; k >= 0; k--)
                {
                    int i = idxs[k];
                    FileEntry tmp = entries[i + 1];
                    entries[i + 1] = entries[i];
                    entries[i] = tmp;
                }
                foreach (int i in idxs) newSel.Add(i + 1);
            }
            RefreshPreviews(true);
            foreach (ListViewItem it in lv.Items) it.Selected = false;
            foreach (int i in newSel) if (i >= 0 && i < lv.Items.Count) lv.Items[i].Selected = true;
            if (newSel.Count > 0 && newSel[0] >= 0 && newSel[0] < lv.Items.Count) lv.Items[newSel[0]].EnsureVisible();
            lv.Focus();
        }

        void SetBusy(bool busy)
        {
            topPanel.Enabled = !busy;
            btnApply.Enabled = !busy;
            lv.Enabled = !busy;
            UseWaitCursor = busy;
            btnApply.Text = busy ? "Обработка…" : "Применить к файлам";
            btnApply.BackColor = busy ? Color.FromArgb(148, 163, 184) : Accent;
        }

        void ApplyChanges()
        {
            if (applying) return;
            bool reverse = IsReverse;
            List<FileEntry> pending = entries.Where(e => e.Changed && !e.LoadError).ToList();
            if (pending.Count == 0)
            {
                MessageBox.Show(this, "Нет файлов, требующих изменения.", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string msg;
            if (reverse)
                msg = string.Format("Переименовать {0} файл(ов) на диске?\n\nНовое имя берётся из заголовка тега или порядкового номера по настройкам.\nСодержимое MP3-файлов не изменяется.", pending.Count);
            else
                msg = string.Format("Изменить заголовок в {0} файл(ах)?\n\nБудут перезаписаны ID3-теги: заголовок изменится, остальные поля и обложка сохранятся.{1}",
                    pending.Count, cbBackup.Checked ? "\nРядом с каждым файлом будет создана резервная копия .bak." : "");
            if (MessageBox.Show(this, msg, AppTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            applying = true;
            SetBusy(true);
            int ok = 0, fail = 0;
            List<string> errors = new List<string>();
            try
            {
                if (reverse)
                {
                    Dictionary<FileEntry, string> tempPaths = new Dictionary<FileEntry, string>();
                    int prep = 0;
                    foreach (FileEntry e in pending)
                    {
                        prep++;
                        lblMessage.Text = string.Format("Переименование: подготовка {0} из {1}…", prep, pending.Count);
                        lblMessage.Refresh();
                        Application.DoEvents();
                        string dir = Path.GetDirectoryName(e.Path);
                        string tmp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".mts-tmp");
                        try
                        {
                            File.Move(e.Path, tmp);
                            tempPaths[e] = tmp;
                        }
                        catch (Exception ex)
                        {
                            e.Error = ex.Message;
                            e.Status = "Ошибка";
                            fail++;
                            errors.Add(e.FileName + ": " + ex.Message);
                        }
                    }
                    int idx = 0;
                    foreach (FileEntry e in pending)
                    {
                        idx++;
                        string tmp;
                        if (!tempPaths.TryGetValue(e, out tmp)) continue;
                        lblMessage.Text = string.Format("Переименование {0} из {1}: {2}", idx, pending.Count, e.FileName);
                        lblMessage.Refresh();
                        Application.DoEvents();
                        string dir = Path.GetDirectoryName(e.Path);
                        string target = Path.Combine(dir, e.NewFileName);
                        try
                        {
                            File.Move(tmp, target);
                            e.Path = target;
                            e.FileName = e.NewFileName;
                            e.NewFileName = e.FileName;
                            e.Changed = false;
                            e.Error = null;
                            e.Status = "Готово";
                            ok++;
                        }
                        catch (Exception ex)
                        {
                            string extra = "";
                            try { File.Move(tmp, Path.Combine(dir, e.FileName)); }
                            catch (Exception ex2) { extra = " (не удалось вернуть исходное имя: " + ex2.Message + ")"; }
                            e.Error = ex.Message + extra;
                            e.Status = "Ошибка";
                            fail++;
                            errors.Add(e.FileName + ": " + ex.Message + extra);
                        }
                    }
                }
                else
                {
                    for (int k = 0; k < pending.Count; k++)
                    {
                        if (IsDisposed) break;
                        FileEntry e = pending[k];
                        lblMessage.Text = string.Format("Обработка {0} из {1}: {2}", k + 1, pending.Count, e.FileName);
                        lblMessage.Refresh();
                        Application.DoEvents();
                        try
                        {
                            string actual = Id3.UpdateTitle(e.Path, e.NewTitle, cbBackup.Checked);
                            e.OldTitle = actual;
                            e.NewTitle = actual;
                            e.Changed = false;
                            e.Error = null;
                            e.Status = "Готово";
                            ok++;
                        }
                        catch (Exception ex)
                        {
                            e.Error = ex.Message;
                            e.Status = "Ошибка";
                            fail++;
                            errors.Add(e.FileName + ": " + ex.Message);
                        }
                    }
                }
            }
            finally
            {
                applying = false;
                SetBusy(false);
            }
            UpdateSummaryAndRows();
            lblMessage.Text = string.Format(reverse ? "Готово: переименовано {0}, ошибок {1}." : "Готово: обновлено {0}, ошибок {1}.", ok, fail);
            if (errors.Count > 0)
            {
                int show = Math.Min(errors.Count, 12);
                string text = (reverse ? "Не удалось переименовать " : "Не удалось изменить ") + fail + " файл(ов):\n\n" + string.Join("\n", errors.Take(show).ToArray());
                if (errors.Count > show) text += "\n… и ещё " + (errors.Count - show) + ".";
                MessageBox.Show(this, text, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                MessageBox.Show(this, reverse ? string.Format("Готово! Переименовано файлов: {0}.", ok) : string.Format("Готово! Обновлено файлов: {0}.", ok), AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        void AttachDrop(Control c)
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnter;
            c.DragLeave += OnDragLeave;
            c.DragDrop += OnDragDrop;
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
                if (!dragActive)
                {
                    dragActive = true;
                    lblDropHint.BackColor = Color.FromArgb(219, 234, 254);
                    lv.BackColor = Color.FromArgb(239, 246, 255);
                }
            }
            else e.Effect = DragDropEffects.None;
        }

        void OnDragLeave(object sender, EventArgs e)
        {
            ResetDragVisual();
        }

        void ResetDragVisual()
        {
            dragActive = false;
            lblDropHint.BackColor = Color.White;
            lv.BackColor = Color.White;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            ResetDragVisual();
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0)
                {
                    e.Effect = DragDropEffects.Copy;
                    AddPaths(paths);
                }
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
