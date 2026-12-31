using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace DisplayManager
{
    /// <summary>Одна иконка рабочего стола. X/Y — координаты экрана, где (0,0) — левый верх основного монитора.</summary>
    internal sealed class IconPos
    {
        public string Name { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
    }

    /// <summary>Снимок раскладки иконок рабочего стола для ОДНОЙ конфигурации мониторов.</summary>
    internal sealed class IconLayout
    {
        /// <summary>Подпись конфигурации мониторов, под которую снята раскладка (пусто = старая версия файла).</summary>
        public string Signature { get; set; } = "";
        public string SavedAt { get; set; } = "";
        public int MonitorCount { get; set; }
        public List<IconPos> Items { get; set; } = new List<IconPos>();

        /// <summary>Раскладка этой же конфигурации, которая была до последнего сохранения.</summary>
        public List<IconPos> PrevItems { get; set; } = new List<IconPos>();

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsEmpty { get { return Items == null || Items.Count == 0; } }
    }

    /// <summary>Файл icons.json: набор раскладок, по одной на каждую конфигурацию мониторов.</summary>
    internal sealed class IconStore
    {
        public int Version { get; set; } = 2;
        public List<IconLayout> Layouts { get; set; } = new List<IconLayout>();
    }

    /// <summary>
    /// Позиции иконок рабочего стола.
    ///
    /// Читаем и пишем через сам список рабочего стола (SysListView32 внутри SHELLDLL_DefView):
    /// LVM_GETITEMPOSITION / LVM_SETITEMPOSITION32. Список живёт в процессе explorer.exe,
    /// поэтому структуры кладём в его же память (VirtualAllocEx + WriteProcessMemory) —
    /// иначе Windows вернёт мусор вместо текста и координат.
    ///
    /// Координаты списка — клиентские, их ноль совпадает с левым верхом виртуального стола.
    /// Наружу отдаём координаты экрана: так раскладка не разъезжается, когда виртуальный
    /// стол меняет размер (монитор сверху/слева от основного).
    /// </summary>
    internal static class DesktopIcons
    {
        // ---- сообщения списка
        private const int LVM_FIRST = 0x1000;
        private const int LVM_GETITEMCOUNT = LVM_FIRST + 4;
        private const int LVM_GETITEMPOSITION = LVM_FIRST + 16;
        private const int LVM_SETITEMPOSITION32 = LVM_FIRST + 49;
        private const int LVM_GETITEMSPACING = LVM_FIRST + 51;
        private const int LVM_GETITEMTEXTW = LVM_FIRST + 115;
        private const int LVM_REDRAWITEMS = LVM_FIRST + 21;

        private const int LVS_AUTOARRANGE = 0x0100;
        private const int LVIF_TEXT = 0x0001;
        private const int GWL_STYLE = -16;

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;

        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;

        // раскладка блока памяти в чужом процессе
        private const int MEM_SIZE = 4096;
        private const int OFF_ITEM = 0;      // LVITEMW
        private const int OFF_TEXT = 512;    // буфер имени (260 wchar)
        private const int OFF_POINT = 2048;  // POINT

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct LVITEMW
        {
            public uint mask;
            public int iItem;
            public int iSubItem;
            public uint state;
            public uint stateMask;
            public IntPtr pszText;
            public int cchTextMax;
            public int iImage;
            public IntPtr lParam;
            public int iIndent;
            public int iGroupId;
            public uint cColumns;
            public IntPtr puColumns;
            public IntPtr piColFmt;
            public int iGroup;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr address, IntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr address, IntPtr size, uint type);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr address, byte[] buffer, IntPtr size, out IntPtr written);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        // ------------------------------------------------------------- файл

        public static string FilePath { get { return Path.Combine(AppPaths.DataDir, "icons.json"); } }

        /// <summary>Старый файл «предыдущей раскладки» — читается только для миграции.</summary>
        public static string PrevFilePath { get { return Path.Combine(AppPaths.DataDir, "icons.prev.json"); } }

        /// <summary>
        /// Подпись конфигурации мониторов: набор прямоугольников активных экранов.
        /// По ней раскладки раскладываются по разным ящикам: 3 монитора, 2, один.
        /// </summary>
        public static string CurrentSignature()
        {
            try
            {
                var monitors = DisplayService.GetActiveMonitors();
                if (monitors == null || monitors.Count == 0) return "";
                var parts = new List<string>();
                foreach (var m in monitors)
                    parts.Add(m.X + "," + m.Y + "," + m.Width + "x" + m.Height);
                parts.Sort(StringComparer.Ordinal);
                return string.Join(";", parts);
            }
            catch (Exception ex) { Log.Warn("Иконки: подпись конфигурации — " + ex.Message); return ""; }
        }

        /// <summary>Влезает ли раскладка целиком в заданный прямоугольник стола.</summary>
        public static bool FitsDesktop(IconLayout layout, Rectangle desktop)
        {
            if (layout == null || layout.IsEmpty) return false;
            foreach (var it in layout.Items)
                if (!desktop.Contains(new Point(it.X, it.Y))) return false;
            return true;
        }

        /// <summary>Отпечаток раскладки — чтобы понять, двигались ли иконки с прошлого замера.</summary>
        public static string Fingerprint(IconLayout layout)
        {
            if (layout == null || layout.Items == null) return "";
            var parts = new List<string>(layout.Items.Count);
            foreach (var it in layout.Items) parts.Add(it.Name + "|" + it.X + "|" + it.Y);
            parts.Sort(StringComparer.Ordinal);
            return string.Join("\n", parts);
        }

        // ---- хранилище: несколько раскладок, по одной на конфигурацию мониторов

        public static IconStore LoadStore()
        {
            var store = new IconStore();
            try
            {
                if (!File.Exists(FilePath)) return store;
                string json = File.ReadAllText(FilePath, Encoding.UTF8);

                if (json.IndexOf("\"Layouts\"", StringComparison.Ordinal) >= 0)
                {
                    var s = JsonSerializer.Deserialize<IconStore>(json, AppConfig.JsonOptions);
                    if (s != null && s.Layouts != null)
                    {
                        if (s.Version > 0) store.Version = s.Version;
                        foreach (var l in s.Layouts)
                        {
                            if (l == null) continue;
                            if (l.Items == null) l.Items = new List<IconPos>();
                            if (l.PrevItems == null) l.PrevItems = new List<IconPos>();
                            store.Layouts.Add(l);
                        }
                    }
                }
                else
                {
                    // старый формат: одна раскладка в корне файла
                    var l = JsonSerializer.Deserialize<IconLayout>(json, AppConfig.JsonOptions);
                    if (l != null)
                    {
                        if (l.Items == null) l.Items = new List<IconPos>();
                        if (l.PrevItems == null) l.PrevItems = new List<IconPos>();
                        l.Signature = "";
                        store.Layouts.Add(l);
                        Log.Info("Иконки: icons.json старого формата — переношу в раскладки по конфигурациям");
                    }
                }

                // миграция старого icons.prev.json: кладём в «предыдущую» той же раскладки
                if (File.Exists(PrevFilePath))
                {
                    try
                    {
                        var p = JsonSerializer.Deserialize<IconLayout>(
                            File.ReadAllText(PrevFilePath, Encoding.UTF8), AppConfig.JsonOptions);
                        if (p != null && p.Items != null && p.Items.Count > 0)
                            foreach (var l in store.Layouts)
                                if (l.Signature == "" && (l.PrevItems == null || l.PrevItems.Count == 0))
                                {
                                    l.PrevItems = p.Items;
                                    break;
                                }
                    }
                    catch { }
                }

                // раскладка из старого формата без подписи: если она влезает в текущий стол,
                // считаем, что она снята именно под текущую конфигурацию — и закрепляем подпись
                bool dirty = false;
                string sig = CurrentSignature();
                Rectangle vs = SystemInformation.VirtualScreen;
                if (sig.Length > 0)
                    foreach (var l in store.Layouts)
                        if (l.Signature == "" && FitsDesktop(l, vs))
                        {
                            l.Signature = sig;
                            dirty = true;
                        }
                if (dirty)
                {
                    SaveStore(store);
                    Log.Info("Иконки: старая раскладка закреплена за текущей конфигурацией мониторов");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Иконки: icons.json не прочитан — " + ex.Message);
            }
            return store;
        }

        public static void SaveStore(IconStore store)
        {
            try
            {
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(store, AppConfig.JsonOptions), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch (Exception ex) { Log.Error("Иконки: не удалось сохранить icons.json", ex); }
        }

        /// <summary>
        /// Лучшая раскладка под текущую конфигурацию мониторов:
        /// 1) точное совпадение подписи; 2) самая свежая, которая целиком влезает в текущий стол.
        /// Если ни одна не подходит — null: иконки НЕ трогаем (иначе они свалятся в кучу).
        /// </summary>
        public static IconLayout Load()
        {
            bool exact;
            return Pick(LoadStore(), out exact);
        }

        private static IconLayout Pick(IconStore store, out bool exact)
        {
            exact = false;
            if (store == null || store.Layouts == null || store.Layouts.Count == 0) return null;

            string sig = CurrentSignature();
            IconLayout best = null;

            if (sig.Length > 0)
                foreach (var l in store.Layouts)
                {
                    if (l.IsEmpty || l.Signature != sig) continue;
                    if (best == null || string.CompareOrdinal(l.SavedAt, best.SavedAt) > 0) best = l;
                }

            if (best != null) { exact = true; return best; }

            Rectangle vs = SystemInformation.VirtualScreen;
            foreach (var l in store.Layouts)
            {
                if (l.IsEmpty || !FitsDesktop(l, vs)) continue;
                if (best == null || string.CompareOrdinal(l.SavedAt, best.SavedAt) > 0) best = l;
            }
            return best;
        }

        /// <summary>Сколько конфигураций мониторов уже запомнено.</summary>
        public static int LayoutCount()
        {
            var s = LoadStore();
            return s.Layouts == null ? 0 : s.Layouts.Count;
        }

        /// <summary>
        /// Запомнить раскладку: кладём в ящик текущей конфигурации мониторов.
        /// Прежний снимок этой же конфигурации остаётся в PrevItems — для «вернуть предыдущую».
        /// </summary>
        public static void Save(IconLayout layout)
        {
            try
            {
                if (layout == null || layout.IsEmpty) return;

                var store = LoadStore();
                string sig = string.IsNullOrEmpty(layout.Signature) ? CurrentSignature() : layout.Signature;
                layout.Signature = sig;
                layout.SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                IconLayout old = null;
                foreach (var l in store.Layouts)
                    if (l.Signature == sig) { old = l; break; }

                if (old != null)
                {
                    store.Layouts.Remove(old);
                    if (Fingerprint(old) != Fingerprint(layout)) layout.PrevItems = old.Items;
                    else layout.PrevItems = old.PrevItems;
                    if (layout.MonitorCount == 0) layout.MonitorCount = old.MonitorCount;
                }

                store.Layouts.Add(layout);

                // держим не больше 10 конфигураций: самые старые — вон
                while (store.Layouts.Count > 10)
                {
                    int oldest = 0;
                    for (int i = 1; i < store.Layouts.Count; i++)
                        if (string.CompareOrdinal(store.Layouts[i].SavedAt, store.Layouts[oldest].SavedAt) < 0) oldest = i;
                    Log.Info("Иконки: забываю старую раскладку (" + store.Layouts[oldest].Signature + ")");
                    store.Layouts.RemoveAt(oldest);
                }

                SaveStore(store);
            }
            catch (Exception ex) { Log.Error("Иконки: не удалось сохранить icons.json", ex); }
        }

        /// <summary>Предыдущая раскладка для текущей конфигурации мониторов.</summary>
        public static IconLayout LoadPrevious()
        {
            try
            {
                var store = LoadStore();
                bool exact;
                var cur = Pick(store, out exact);
                if (cur == null) return null;
                if (cur.PrevItems == null || cur.PrevItems.Count == 0) return null;

                return new IconLayout
                {
                    Signature = cur.Signature,
                    SavedAt = cur.SavedAt,
                    MonitorCount = cur.MonitorCount,
                    Items = cur.PrevItems,
                    PrevItems = cur.Items
                };
            }
            catch (Exception ex)
            {
                Log.Warn("Иконки: предыдущая раскладка не прочитана — " + ex.Message);
                return null;
            }
        }

        // ------------------------------------------------------------- поиск списка

        /// <summary>Список иконок рабочего стола. На Win10/11 он живёт то в Progman, то в WorkerW.</summary>
        public static IntPtr FindDesktopListView()
        {
            IntPtr defView = IntPtr.Zero;

            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
                defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);

            if (defView == IntPtr.Zero)
            {
                IntPtr worker = IntPtr.Zero;
                while ((worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
                {
                    IntPtr dv = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (dv != IntPtr.Zero) { defView = dv; break; }
                }
            }

            if (defView == IntPtr.Zero) return IntPtr.Zero;
            return FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
        }

        /// <summary>Включено ли «Упорядочить значки автоматически» — тогда позиции ставить нельзя.</summary>
        public static bool AutoArrangeOn()
        {
            IntPtr list = FindDesktopListView();
            if (list == IntPtr.Zero) return false;
            long style = GetWindowLongPtr(list, GWL_STYLE).ToInt64();
            return (style & LVS_AUTOARRANGE) != 0;
        }

        /// <summary>Сколько иконок на рабочем столе прямо сейчас (0 — если не смогли прочитать).</summary>
        public static int Count()
        {
            IntPtr list = FindDesktopListView();
            if (list == IntPtr.Zero) return 0;
            return (int)SendMessage(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
        }

        // ------------------------------------------------------------- чтение

        /// <summary>Снять текущую раскладку. null — не получилось (нет списка / нет доступа).</summary>
        public static IconLayout Capture(bool quiet = false)
        {
            IntPtr list = FindDesktopListView();
            if (list == IntPtr.Zero)
            {
                Log.Warn("Иконки: список рабочего стола не найден");
                return null;
            }

            IntPtr hp = OpenExplorer(list);
            if (hp == IntPtr.Zero) return null;

            IntPtr mem = IntPtr.Zero;
            try
            {
                mem = VirtualAllocEx(hp, IntPtr.Zero, (IntPtr)MEM_SIZE, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (mem == IntPtr.Zero)
                {
                    Log.Warn("Иконки: не выделить память в explorer, код " + Marshal.GetLastWin32Error());
                    return null;
                }

                int count = (int)SendMessage(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
                if (count <= 0) return null;

                int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
                int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);

                var layout = new IconLayout
                {
                    SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    MonitorCount = SafeMonitorCount()
                };

                for (int i = 0; i < count; i++)
                {
                    string name = ItemText(hp, list, mem, i);
                    Point p;
                    if (!ItemPosition(hp, list, mem, i, out p)) continue;
                    layout.Items.Add(new IconPos { Name = name, X = p.X + vx, Y = p.Y + vy });
                }

                if (!quiet) Log.Info("Иконки: снято " + layout.Items.Count + " из " + count);
                return layout;
            }
            catch (Exception ex)
            {
                Log.Error("Иконки: сбой чтения раскладки", ex);
                return null;
            }
            finally
            {
                if (mem != IntPtr.Zero) VirtualFreeEx(hp, mem, IntPtr.Zero, MEM_RELEASE);
                CloseHandle(hp);
            }
        }

        private static string ItemText(IntPtr hp, IntPtr list, IntPtr mem, int index)
        {
            var item = new LVITEMW
            {
                mask = LVIF_TEXT,
                iItem = index,
                iSubItem = 0,
                pszText = IntPtr.Add(mem, OFF_TEXT),
                cchTextMax = 260
            };

            byte[] raw = StructBytes(item);
            IntPtr written;
            if (!WriteProcessMemory(hp, IntPtr.Add(mem, OFF_ITEM), raw, (IntPtr)raw.Length, out written))
                return "";

            SendMessage(list, LVM_GETITEMTEXTW, (IntPtr)index, IntPtr.Add(mem, OFF_ITEM));

            var buf = new byte[520];
            IntPtr read;
            if (!ReadProcessMemory(hp, IntPtr.Add(mem, OFF_TEXT), buf, (IntPtr)buf.Length, out read))
                return "";

            int len = 0;
            while (len + 1 < buf.Length && !(buf[len] == 0 && buf[len + 1] == 0)) len += 2;
            return Encoding.Unicode.GetString(buf, 0, len);
        }

        private static bool ItemPosition(IntPtr hp, IntPtr list, IntPtr mem, int index, out Point point)
        {
            point = Point.Empty;
            IntPtr pt = IntPtr.Add(mem, OFF_POINT);

            SendMessage(list, LVM_GETITEMPOSITION, (IntPtr)index, pt);

            var buf = new byte[8];
            IntPtr read;
            if (!ReadProcessMemory(hp, pt, buf, (IntPtr)buf.Length, out read)) return false;

            point = new Point(BitConverter.ToInt32(buf, 0), BitConverter.ToInt32(buf, 4));
            return true;
        }

        // ------------------------------------------------------------- запись

        /// <summary>
        /// Вернуть раскладку. keepOnPrimary — всё, что оказалось не на основном мониторе,
        /// разложить по свободным клеткам основного.
        /// </summary>
        public static bool Apply(IconLayout layout, bool keepOnPrimary, out int moved, out string error)
        {
            return Apply(layout, keepOnPrimary, out moved, out error, null, false);
        }

        /// <summary>То же, но с отчётом и/или без записи (dryRun) — для диагностики.</summary>
        public static bool Apply(IconLayout layout, bool keepOnPrimary, out int moved, out string error, List<string> report, bool dryRun)
        {
            moved = 0;
            error = "";

            if (layout == null || layout.IsEmpty) { error = "нет сохранённой раскладки"; return false; }

            // раскладка снята под другую конфигурацию мониторов: часть иконок уедет за пределы
            // стола, и Windows свалит их в кучу. Такую не применяем никогда.
            Rectangle vscreen = SystemInformation.VirtualScreen;
            if (!FitsDesktop(layout, vscreen))
            {
                int outside = 0;
                foreach (var it in layout.Items)
                    if (!vscreen.Contains(new Point(it.X, it.Y))) outside++;
                if (!keepOnPrimary)
                {
                    error = outside + " иконок не влезают в текущий стол (другая конфигурация мониторов)";
                    return false;
                }
                Log.Info("Иконки: " + outside + " иконок не влезают в текущий стол — раскладываю по свободным клеткам основного");
            }

            IntPtr list = FindDesktopListView();
            if (list == IntPtr.Zero) { error = "список рабочего стола не найден"; return false; }

            if (AutoArrangeOn())
            {
                error = "включено «Упорядочить значки автоматически»";
                return false;
            }

            IntPtr hp = OpenExplorer(list);
            if (hp == IntPtr.Zero) { error = "нет доступа к процессу explorer"; return false; }

            IntPtr mem = IntPtr.Zero;
            try
            {
                mem = VirtualAllocEx(hp, IntPtr.Zero, (IntPtr)MEM_SIZE, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (mem == IntPtr.Zero) { error = "не выделить память в explorer"; return false; }

                int count = (int)SendMessage(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
                if (count <= 0) { error = "на рабочем столе нет иконок"; return false; }

                // что сейчас лежит на столе: имя -> индекс
                var current = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var nameByIndex = new Dictionary<int, string>();
                for (int i = 0; i < count; i++)
                {
                    string name = ItemText(hp, list, mem, i);
                    if (string.IsNullOrEmpty(name)) continue;
                    nameByIndex[i] = name;
                    if (!current.ContainsKey(name)) current[name] = i;
                }

                int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
                int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);

                Rectangle primary = Screen.PrimaryScreen != null
                    ? Screen.PrimaryScreen.Bounds
                    : SystemInformation.VirtualScreen;

                // прямоугольник основного в координатах списка
                var area = new Rectangle(primary.X - vx, primary.Y - vy, primary.Width, primary.Height);
                Size cell = ItemSpacing(list);

                // 1. желаемые позиции по именам
                var desired = new List<KeyValuePair<int, Point>>();
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var it in layout.Items)
                {
                    if (string.IsNullOrEmpty(it.Name) || taken.Contains(it.Name)) continue;
                    int idx;
                    if (!current.TryGetValue(it.Name, out idx)) continue;   // иконки больше нет — пропускаем
                    taken.Add(it.Name);
                    desired.Add(new KeyValuePair<int, Point>(idx, new Point(it.X - vx, it.Y - vy)));
                }

                if (desired.Count == 0) { error = "ни одна иконка из раскладки не найдена на столе"; return false; }

                // 2. клетки, занятые теми, кто и так остаётся на основном
                var busy = new HashSet<long>();
                foreach (var kv in desired)
                    if (area.Contains(kv.Value)) busy.Add(CellKey(kv.Value, area, cell));

                // фаза сетки: Windows ставит иконки не в 0,0, а со сдвигом (например 16,48).
                // Берём её у первой иконки, которая уже лежит на основном — тогда зажатые
                // иконки встанут ровно в ту же сетку, а не на 16 px влево.
                Point phase = Point.Empty;
                foreach (var kv in desired)
                {
                    if (!area.Contains(kv.Value)) continue;
                    phase = new Point(
                        ((kv.Value.X - area.X) % cell.Width + cell.Width) % cell.Width,
                        ((kv.Value.Y - area.Y) % cell.Height + cell.Height) % cell.Height);
                    break;
                }

                // 3. расставляем
                foreach (var kv in desired)
                {
                    Point p = kv.Value;
                    bool clamp = keepOnPrimary && !area.Contains(p);
                    if (clamp) p = FreeCell(busy, area, cell, phase);
                    if (!dryRun) SetPosition(hp, list, mem, kv.Key, p);
                    moved++;

                    if (report != null)
                    {
                        string nm;
                        if (!nameByIndex.TryGetValue(kv.Key, out nm)) nm = "#" + kv.Key;
                        report.Add(nm + ": " + kv.Value.X + "," + kv.Value.Y +
                            (clamp ? "  ->  " + p.X + "," + p.Y + " (с чужого монитора)" : ""));
                    }
                }

                // 4. иконки, которых в раскладке нет (новые) — если включён режим «только основной»,
                //    снимаем с чужих мониторов в свободные клетки основного
                if (keepOnPrimary)
                {
                    foreach (var kv in current)
                    {
                        if (taken.Contains(kv.Key)) continue;
                        Point p;
                        if (!ItemPosition(hp, list, mem, kv.Value, out p)) continue;
                        if (area.Contains(p)) continue;
                        Point np = FreeCell(busy, area, cell, phase);
                        if (!dryRun) SetPosition(hp, list, mem, kv.Value, np);
                        if (report != null)
                            report.Add(kv.Key + ": " + p.X + "," + p.Y + "  ->  " + np.X + "," + np.Y + " (новая, с чужого монитора)");
                        moved++;
                    }
                }

                if (!dryRun) SendMessage(list, LVM_REDRAWITEMS, IntPtr.Zero, (IntPtr)(count - 1));

                Log.Info("Иконки: расставлено " + moved + " шт., клетка " + cell.Width + "x" + cell.Height +
                         ", основной " + area.X + "," + area.Y + " " + area.Width + "x" + area.Height);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("Иконки: сбой расстановки", ex);
                return false;
            }
            finally
            {
                if (mem != IntPtr.Zero) VirtualFreeEx(hp, mem, IntPtr.Zero, MEM_RELEASE);
                CloseHandle(hp);
            }
        }

        private static void SetPosition(IntPtr hp, IntPtr list, IntPtr mem, int index, Point p)
        {
            IntPtr pt = IntPtr.Add(mem, OFF_POINT);
            var raw = new byte[8];
            Array.Copy(BitConverter.GetBytes(p.X), 0, raw, 0, 4);
            Array.Copy(BitConverter.GetBytes(p.Y), 0, raw, 4, 4);

            IntPtr written;
            if (!WriteProcessMemory(hp, pt, raw, (IntPtr)raw.Length, out written)) return;

            SendMessage(list, LVM_SETITEMPOSITION32, (IntPtr)index, pt);
        }

        /// <summary>Шаг сетки иконок (в пикселях экрана). Для рабочего стола — wParam = 0, иначе врёт (96x16).</summary>
        private static Size ItemSpacing(IntPtr list)
        {
            foreach (var wp in new[] { IntPtr.Zero, (IntPtr)1 })
            {
                try
                {
                    long r = SendMessage(list, LVM_GETITEMSPACING, wp, IntPtr.Zero).ToInt64();
                    int cx = (int)(r & 0xFFFF);
                    int cy = (int)((r >> 16) & 0xFFFF);
                    if (cx > 20 && cy > 20) return new Size(cx, cy);
                }
                catch { }
            }
            return new Size(76, 94);
        }

        private static long CellKey(Point p, Rectangle area, Size cell)
        {
            int c = (p.X - area.X) / Math.Max(1, cell.Width);
            int r = (p.Y - area.Y) / Math.Max(1, cell.Height);
            return ((long)(uint)c << 32) | (uint)r;
        }

        /// <summary>Первая свободная клетка основного монитора (слева-направо, сверху-вниз).</summary>
        private static Point FreeCell(HashSet<long> busy, Rectangle area, Size cell, Point phase)
        {
            int cols = Math.Max(1, area.Width / Math.Max(1, cell.Width));
            int rows = Math.Max(1, area.Height / Math.Max(1, cell.Height));

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    long key = ((long)(uint)c << 32) | (uint)r;
                    if (busy.Contains(key)) continue;
                    busy.Add(key);
                    return new Point(area.X + c * cell.Width + phase.X, area.Y + r * cell.Height + phase.Y);
                }
            }
            return new Point(area.X + phase.X, area.Y + phase.Y);
        }

        // ------------------------------------------------------------- проверки

        /// <summary>Похожа ли раскладка на живую: все иконки внутри виртуального стола.</summary>
        public static bool IsSane(IconLayout layout, out string why)
        {
            why = "";
            if (layout == null || layout.IsEmpty) { why = "пусто"; return false; }

            Rectangle vs = SystemInformation.VirtualScreen;
            int outside = 0;
            foreach (var it in layout.Items)
                if (!vs.Contains(new Point(it.X, it.Y))) outside++;

            if (outside > 0)
            {
                why = outside + " иконок за пределами экрана";
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------- мелочи

        private static IntPtr OpenExplorer(IntPtr list)
        {
            uint pid;
            GetWindowThreadProcessId(list, out pid);
            if (pid == 0) { Log.Warn("Иконки: не определился процесс рабочего стола"); return IntPtr.Zero; }

            IntPtr hp = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
            if (hp == IntPtr.Zero)
                Log.Warn("Иконки: не открыть процесс explorer, код " + Marshal.GetLastWin32Error());
            return hp;
        }

        private static byte[] StructBytes<T>(T value) where T : struct
        {
            int size = Marshal.SizeOf(typeof(T));
            var buf = new byte[size];
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(value, p, false);
                Marshal.Copy(p, buf, 0, size);
            }
            finally { Marshal.FreeHGlobal(p); }
            return buf;
        }

        private static int SafeMonitorCount()
        {
            try { return DisplayService.GetActiveMonitors().Count; }
            catch { return 0; }
        }
    }
}
