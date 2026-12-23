using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// Docs pages are kept as the page editor's own JSON (TipTap: doc, paragraph, heading, lists, checklists, tables,
/// callouts, code). Claude reads and writes them as Markdown, so this turns one into the other. It knows the blocks
/// the page editor offers: headings (#, ##, ###), paragraphs, bulleted, numbered and checklist items (nested by
/// indenting), quotes, callout boxes ("> [!NOTE]", TIP, WARNING, IMPORTANT), code blocks, dividing lines and tables
/// with a header row; and inside a line bold, italic, strike, code and links. Colours, highlights and alignment
/// have no Markdown and are left out when a page is read; nothing else is lost.
/// </summary>
public static class PageMarkdown
{
    // ── Markdown → page ─────────────────────────────────────────────────────────────────────────

    /// <summary>The editor's JSON for a page written in Markdown.</summary>
    public static JsonObject ToPage(string? markdown)
    {
        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(ExpandTabs).ToList();
        var blocks = ParseBlocks(lines);
        if (blocks.Count == 0) blocks.Add(Paragraph(new List<JsonObject>()));
        return new JsonObject { ["type"] = "doc", ["content"] = Array(blocks) };
    }

    /// <summary>The page as the editor's JSON text, the way the CMS saves it.</summary>
    public static string ToPageJson(string? markdown) => ToPage(markdown).ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    private static readonly Regex HeadingRx = new(@"^(#{1,6})\s+(.*?)(\s+#+)?\s*$");
    private static readonly Regex RuleRx = new(@"^([-*_])(\s*\1){2,}\s*$");
    private static readonly Regex ListRx = new(@"^( *)([-*+]|\d{1,9}[.)])\s+(.*)$");
    private static readonly Regex TaskRx = new(@"^\[( |x|X)\]\s+(.*)$");
    private static readonly Regex CalloutRx = new(@"^\[!(note|tip|warning|important|caution)\]\s*(.*)$", RegexOptions.IgnoreCase);

    private static string ExpandTabs(string line)
    {
        var i = 0;
        var sb = new StringBuilder();
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            sb.Append(line[i] == '\t' ? "    " : " ");
            i++;
        }
        return sb.Append(line, i, line.Length - i).ToString();
    }

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    private static int Indent(string line)
    {
        var n = 0;
        while (n < line.Length && line[n] == ' ') n++;
        return n;
    }

    private static bool IsTableSeparator(string line)
    {
        var t = line.Trim();
        return t.Contains('|') && t.Contains('-') && t.All(c => c == '|' || c == '-' || c == ':' || c == ' ');
    }

    private static bool IsTableStart(List<string> lines, int i) =>
        lines[i].TrimStart().StartsWith('|') && i + 1 < lines.Count && IsTableSeparator(lines[i + 1]);

    /// <summary>Whether line i begins a block other than a paragraph (so a paragraph ends before it).</summary>
    private static bool StartsBlock(List<string> lines, int i)
    {
        var t = lines[i].TrimStart();
        return t.StartsWith("```") || HeadingRx.IsMatch(t) || RuleRx.IsMatch(t) || t.StartsWith('>')
            || ListRx.IsMatch(lines[i]) || IsTableStart(lines, i);
    }

    private static List<JsonObject> ParseBlocks(List<string> lines)
    {
        var blocks = new List<JsonObject>();
        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (IsBlank(line)) { i++; continue; }
            var t = line.TrimStart();

            if (t.StartsWith("```"))
            {
                var fence = t.StartsWith("````") ? "````" : "```";
                var language = t.Substring(fence.Length).Trim();
                var code = new List<string>();
                i++;
                while (i < lines.Count && !lines[i].TrimStart().StartsWith(fence)) { code.Add(lines[i]); i++; }
                i++;
                blocks.Add(CodeBlock(string.Join("\n", code), language));
                continue;
            }

            var h = HeadingRx.Match(t);
            if (h.Success)
            {
                blocks.Add(new JsonObject
                {
                    ["type"] = "heading",
                    ["attrs"] = new JsonObject { ["level"] = Math.Min(3, h.Groups[1].Length) },
                    ["content"] = Array(Inline(h.Groups[2].Value)),
                }.WithoutEmptyContent());
                i++;
                continue;
            }

            if (RuleRx.IsMatch(t)) { blocks.Add(new JsonObject { ["type"] = "horizontalRule" }); i++; continue; }

            if (IsTableStart(lines, i)) { blocks.Add(ParseTable(lines, ref i)); continue; }

            if (t.StartsWith('>')) { blocks.Add(ParseQuote(lines, ref i)); continue; }

            if (ListRx.IsMatch(line)) { blocks.Add(ParseList(lines, ref i)); continue; }

            var paragraph = new List<string> { line };
            i++;
            while (i < lines.Count && !IsBlank(lines[i]) && !StartsBlock(lines, i)) { paragraph.Add(lines[i]); i++; }
            blocks.Add(Paragraph(InlineLines(paragraph)));
        }
        return blocks;
    }

    /// <summary>Lines of one paragraph: joined by a space, or by a line break where a line ends in two spaces or a backslash.</summary>
    private static List<JsonObject> InlineLines(List<string> lines)
    {
        var nodes = new List<JsonObject>();
        for (var k = 0; k < lines.Count; k++)
        {
            var raw = lines[k];
            var hard = raw.EndsWith("  ") || raw.TrimEnd().EndsWith('\\');
            var text = raw.Trim();
            if (text.EndsWith('\\')) text = text.Substring(0, text.Length - 1).TrimEnd();
            nodes.AddRange(Inline(text));
            if (k < lines.Count - 1)
            {
                if (hard) nodes.Add(new JsonObject { ["type"] = "hardBreak" });
                else nodes.Add(Text(" ", new List<JsonObject>()));
            }
        }
        return MergeText(nodes);
    }

    private static JsonObject ParseQuote(List<string> lines, ref int i)
    {
        var inner = new List<string>();
        while (i < lines.Count && lines[i].TrimStart().StartsWith('>'))
        {
            var t = lines[i].TrimStart().Substring(1);
            if (t.StartsWith(' ')) t = t.Substring(1);
            inner.Add(t);
            i++;
        }
        var first = inner.FindIndex(l => !IsBlank(l));
        if (first >= 0)
        {
            var c = CalloutRx.Match(inner[first].Trim());
            if (c.Success)
            {
                var tone = c.Groups[1].Value.ToLowerInvariant();
                if (tone == "caution") tone = "warning";
                inner[first] = c.Groups[2].Value;
                var content = ParseBlocks(inner);
                if (content.Count == 0) content.Add(Paragraph(new List<JsonObject>()));
                return new JsonObject { ["type"] = "callout", ["attrs"] = new JsonObject { ["tone"] = tone }, ["content"] = Array(content) };
            }
        }
        var blocks = ParseBlocks(inner);
        if (blocks.Count == 0) blocks.Add(Paragraph(new List<JsonObject>()));
        return new JsonObject { ["type"] = "blockquote", ["content"] = Array(blocks) };
    }

    private static JsonObject ParseList(List<string> lines, ref int i)
    {
        var first = ListRx.Match(lines[i]);
        var indent = first.Groups[1].Length;
        var ordered = char.IsDigit(first.Groups[2].Value[0]);
        var isTask = !ordered && TaskRx.IsMatch(first.Groups[3].Value);
        var start = ordered && int.TryParse(first.Groups[2].Value.TrimEnd('.', ')'), out var s) ? s : 1;
        var items = new List<JsonObject>();

        while (i < lines.Count)
        {
            var m = ListRx.Match(lines[i]);
            if (!m.Success || m.Groups[1].Length != indent) break;
            if (char.IsDigit(m.Groups[2].Value[0]) != ordered) break;
            var text = m.Groups[3].Value;
            var tm = TaskRx.Match(text);
            if (!ordered && isTask != tm.Success) break;
            var done = false;
            if (isTask) { done = tm.Groups[1].Value != " "; text = tm.Groups[2].Value; }

            var itemLines = new List<string> { text };
            var nested = new List<string>();
            i++;
            while (i < lines.Count)
            {
                var l = lines[i];
                if (IsBlank(l))
                {
                    var j = i + 1;
                    while (j < lines.Count && IsBlank(lines[j])) j++;
                    if (j < lines.Count && Indent(lines[j]) > indent) { nested.Add(string.Empty); i++; continue; }
                    break;
                }
                if (Indent(l) > indent) { nested.Add(l); i++; continue; }
                // A plain line straight after an item carries on its text.
                if (nested.Count == 0 && !StartsBlock(lines, i)) { itemLines.Add(l); i++; continue; }
                break;
            }

            var content = new List<JsonObject> { Paragraph(InlineLines(itemLines)) };
            content.AddRange(ParseBlocks(Dedent(nested)));
            items.Add(isTask
                ? new JsonObject { ["type"] = "taskItem", ["attrs"] = new JsonObject { ["checked"] = done }, ["content"] = Array(content) }
                : new JsonObject { ["type"] = "listItem", ["content"] = Array(content) });
        }

        if (isTask) return new JsonObject { ["type"] = "taskList", ["content"] = Array(items) };
        if (ordered) return new JsonObject { ["type"] = "orderedList", ["attrs"] = new JsonObject { ["start"] = start }, ["content"] = Array(items) };
        return new JsonObject { ["type"] = "bulletList", ["content"] = Array(items) };
    }

    private static List<string> Dedent(List<string> lines)
    {
        var filled = lines.Where(l => !IsBlank(l)).ToList();
        if (filled.Count == 0) return lines;
        var cut = filled.Min(Indent);
        return lines.Select(l => IsBlank(l) ? string.Empty : l.Substring(Math.Min(cut, l.Length))).ToList();
    }

    private static JsonObject ParseTable(List<string> lines, ref int i)
    {
        var header = SplitRow(lines[i]);
        i += 2;
        var rows = new List<List<string>>();
        while (i < lines.Count && lines[i].TrimStart().StartsWith('|')) { rows.Add(SplitRow(lines[i])); i++; }
        var cols = Math.Max(1, header.Count);

        var tableRows = new List<JsonObject> { Row(header, cols, "tableHeader") };
        tableRows.AddRange(rows.Select(r => Row(r, cols, "tableCell")));
        return new JsonObject { ["type"] = "table", ["content"] = Array(tableRows) };
    }

    private static JsonObject Row(List<string> cells, int cols, string kind)
    {
        var list = new List<JsonObject>();
        for (var c = 0; c < cols; c++)
        {
            var text = c < cells.Count ? cells[c] : string.Empty;
            list.Add(new JsonObject
            {
                ["type"] = kind,
                ["attrs"] = new JsonObject { ["colspan"] = 1, ["rowspan"] = 1, ["colwidth"] = null },
                ["content"] = new JsonArray(Paragraph(Inline(text))),
            });
        }
        return new JsonObject { ["type"] = "tableRow", ["content"] = Array(list) };
    }

    private static List<string> SplitRow(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('|')) t = t.Substring(1);
        if (t.EndsWith('|') && !t.EndsWith("\\|")) t = t.Substring(0, t.Length - 1);
        var cells = new List<string>();
        var sb = new StringBuilder();
        for (var k = 0; k < t.Length; k++)
        {
            if (t[k] == '\\' && k + 1 < t.Length && t[k + 1] == '|') { sb.Append('|'); k++; continue; }
            if (t[k] == '|') { cells.Add(sb.ToString().Trim()); sb.Clear(); continue; }
            sb.Append(t[k]);
        }
        cells.Add(sb.ToString().Trim());
        return cells;
    }

    private static JsonObject CodeBlock(string code, string language)
    {
        var node = new JsonObject
        {
            ["type"] = "codeBlock",
            ["attrs"] = new JsonObject { ["language"] = string.IsNullOrWhiteSpace(language) ? null : language },
        };
        if (code.Length > 0) node["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = code });
        return node;
    }

    private static JsonObject Paragraph(List<JsonObject> inline) =>
        new JsonObject { ["type"] = "paragraph", ["content"] = Array(inline) }.WithoutEmptyContent();

    // ── inline ──

    private const string Escapable = "\\`*_{}[]()#+-.!|~>";

    private static List<JsonObject> Inline(string s)
    {
        var nodes = new List<JsonObject>();
        ParseInline(s, new List<JsonObject>(), nodes);
        return MergeText(nodes);
    }

    private static void ParseInline(string s, List<JsonObject> marks, List<JsonObject> output)
    {
        var sb = new StringBuilder();
        void Flush()
        {
            if (sb.Length > 0) output.Add(Text(sb.ToString(), marks));
            sb.Clear();
        }

        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];

            if (c == '\\' && i + 1 < s.Length && Escapable.Contains(s[i + 1])) { sb.Append(s[i + 1]); i += 2; continue; }

            if (c == '`')
            {
                var end = s.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    output.Add(Text(s.Substring(i + 1, end - i - 1), With(marks, Mark("code"))));
                    i = end + 1;
                    continue;
                }
            }

            if (c == '[')
            {
                var close = FindClose(s, i);
                if (close > i && close + 1 < s.Length && s[close + 1] == '(')
                {
                    var paren = s.IndexOf(')', close + 2);
                    if (paren > close)
                    {
                        var href = s.Substring(close + 2, paren - close - 2).Trim();
                        if (SafeHref(href))
                        {
                            Flush();
                            ParseInline(s.Substring(i + 1, close - i - 1), With(marks, Link(href)), output);
                            i = paren + 1;
                            continue;
                        }
                    }
                }
            }

            if ((c == '*' || c == '_') && i + 1 < s.Length && s[i + 1] == c && Opens(s, i, 2))
            {
                var delim = new string(c, 2);
                var end = FindCloser(s, i + 2, delim);
                if (end > i + 2)
                {
                    Flush();
                    ParseInline(s.Substring(i + 2, end - i - 2), With(marks, Mark("bold")), output);
                    i = end + 2;
                    continue;
                }
            }

            if (c == '~' && i + 1 < s.Length && s[i + 1] == '~' && Opens(s, i, 2))
            {
                var end = FindCloser(s, i + 2, "~~");
                if (end > i + 2)
                {
                    Flush();
                    ParseInline(s.Substring(i + 2, end - i - 2), With(marks, Mark("strike")), output);
                    i = end + 2;
                    continue;
                }
            }

            if ((c == '*' || c == '_') && Opens(s, i, 1) && (c == '*' || i == 0 || !char.IsLetterOrDigit(s[i - 1])))
            {
                var end = FindCloser(s, i + 1, c.ToString());
                if (end > i + 1 && (c == '*' || end + 1 >= s.Length || !char.IsLetterOrDigit(s[end + 1])))
                {
                    Flush();
                    ParseInline(s.Substring(i + 1, end - i - 1), With(marks, Mark("italic")), output);
                    i = end + 1;
                    continue;
                }
            }

            if ((c == 'h' || c == 'H') && !marks.Any(m => (string?)m["type"] == "link") && (i == 0 || !char.IsLetterOrDigit(s[i - 1])))
            {
                var url = BareUrl(s, i);
                if (url != null)
                {
                    Flush();
                    output.Add(Text(url, With(marks, Link(url))));
                    i += url.Length;
                    continue;
                }
            }

            sb.Append(c);
            i++;
        }
        Flush();
    }

    /// <summary>A delimiter opens emphasis when the character after it is not a space.</summary>
    private static bool Opens(string s, int i, int length) => i + length < s.Length && !char.IsWhiteSpace(s[i + length]);

    /// <summary>Where the closing delimiter is: not preceded by a space, not escaped; -1 when there is none.</summary>
    private static int FindCloser(string s, int from, string delim)
    {
        var k = from;
        while (k <= s.Length - delim.Length)
        {
            if (s[k] == '\\') { k += 2; continue; }
            if (s[k] == '`')
            {
                var end = s.IndexOf('`', k + 1);
                if (end > k) { k = end + 1; continue; }
            }
            if (string.CompareOrdinal(s, k, delim, 0, delim.Length) == 0 && k > from && !char.IsWhiteSpace(s[k - 1]))
            {
                // "**" is not a closer for "*" when looking for a single one.
                if (delim.Length == 1 && k + 1 < s.Length && s[k + 1] == delim[0]) { k += 2; continue; }
                return k;
            }
            k++;
        }
        return -1;
    }

    private static int FindClose(string s, int open)
    {
        var depth = 0;
        for (var k = open; k < s.Length; k++)
        {
            if (s[k] == '\\') { k++; continue; }
            if (s[k] == '[') depth++;
            else if (s[k] == ']' && --depth == 0) return k;
        }
        return -1;
    }

    private static string? BareUrl(string s, int i)
    {
        string? scheme = null;
        if (string.Compare(s, i, "https://", 0, 8, StringComparison.OrdinalIgnoreCase) == 0) scheme = "https://";
        else if (string.Compare(s, i, "http://", 0, 7, StringComparison.OrdinalIgnoreCase) == 0) scheme = "http://";
        if (scheme == null) return null;
        var end = i;
        while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] != '<' && s[end] != '>') end++;
        var url = s.Substring(i, end - i).TrimEnd('.', ',', ';', ':', '!', '?', ')', '\'', '"');
        return url.Length > scheme.Length ? url : null;
    }

    /// <summary>Only web, mail and phone links, and addresses on the same site; anything else stays as text.</summary>
    private static bool SafeHref(string href)
    {
        if (href.Length == 0 || href.Length > 2000 || href.Any(char.IsWhiteSpace)) return false;
        if (href.StartsWith('/') || href.StartsWith('#')) return true;
        return href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase);
    }

    private static JsonObject Mark(string type) => new JsonObject { ["type"] = type };

    private static JsonObject Link(string href) => new JsonObject
    {
        ["type"] = "link",
        ["attrs"] = new JsonObject { ["href"] = href, ["target"] = "_blank", ["rel"] = "noopener noreferrer nofollow", ["class"] = null },
    };

    private static List<JsonObject> With(List<JsonObject> marks, JsonObject mark)
    {
        var list = marks.Where(m => (string?)m["type"] != (string?)mark["type"]).Select(m => (JsonObject)m.DeepClone()).ToList();
        list.Add(mark);
        return list;
    }

    private static JsonObject Text(string text, List<JsonObject> marks)
    {
        var node = new JsonObject { ["type"] = "text", ["text"] = text };
        if (marks.Count > 0) node["marks"] = Array(marks.Select(m => (JsonObject)m.DeepClone()));
        return node;
    }

    /// <summary>Joins neighbouring text with the same marks, and drops empty text (the editor refuses it).</summary>
    private static List<JsonObject> MergeText(List<JsonObject> nodes)
    {
        var merged = new List<JsonObject>();
        foreach (var n in nodes)
        {
            if ((string?)n["type"] == "text" && string.IsNullOrEmpty((string?)n["text"])) continue;
            var last = merged.Count > 0 ? merged[^1] : null;
            if (last != null && (string?)last["type"] == "text" && (string?)n["type"] == "text"
                && (last["marks"]?.ToJsonString() ?? "") == (n["marks"]?.ToJsonString() ?? ""))
            {
                last["text"] = (string?)last["text"] + (string?)n["text"];
                continue;
            }
            merged.Add(n);
        }
        return merged;
    }

    private static JsonArray Array(IEnumerable<JsonObject> nodes)
    {
        var a = new JsonArray();
        foreach (var n in nodes) a.Add(n.Parent is null ? n : n.DeepClone());
        return a;
    }

    private static JsonObject WithoutEmptyContent(this JsonObject node)
    {
        if (node["content"] is JsonArray a && a.Count == 0) node.Remove("content");
        return node;
    }

    // ── page → Markdown ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A saved page as Markdown. A page that is not the editor's JSON (an old page saved as text) comes back as it
    /// is; an empty page as an empty string.
    /// </summary>
    public static string ToMarkdown(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return string.Empty;
        JsonNode? root;
        try { root = JsonNode.Parse(content); }
        catch (JsonException) { return content; }
        if (root is not JsonObject doc) return content;
        var sb = new StringBuilder();
        WriteBlocks(sb, doc["content"] as JsonArray, string.Empty);
        return sb.ToString().TrimEnd() + "\n";
    }

    private static void WriteBlocks(StringBuilder sb, JsonArray? blocks, string prefix)
    {
        if (blocks == null) return;
        var first = true;
        foreach (var node in blocks.OfType<JsonObject>())
        {
            if (!first) sb.Append(prefix.TrimEnd()).Append('\n');
            first = false;
            WriteBlock(sb, node, prefix);
        }
    }

    private static void Line(StringBuilder sb, string prefix, string text) => sb.Append(prefix).Append(text).Append('\n');

    private static void WriteBlock(StringBuilder sb, JsonObject node, string prefix)
    {
        var type = (string?)node["type"];
        var content = node["content"] as JsonArray;
        switch (type)
        {
            case "paragraph":
                foreach (var l in InlineMarkdown(content, hardBreaks: true).Split('\n')) Line(sb, prefix, l);
                break;
            case "heading":
                var level = node["attrs"]?["level"]?.GetValue<int>() ?? 2;
                Line(sb, prefix, new string('#', Math.Clamp(level, 1, 3)) + " " + InlineMarkdown(content, hardBreaks: false));
                break;
            case "bulletList":
            case "orderedList":
            case "taskList":
                var number = node["attrs"]?["start"]?.GetValue<int>() ?? 1;
                foreach (var item in content?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                {
                    var marker = type == "orderedList" ? $"{number++}. "
                        : type == "taskList" ? (item["attrs"]?["checked"]?.GetValue<bool>() == true ? "- [x] " : "- [ ] ")
                        : "- ";
                    WriteListItem(sb, item, prefix, marker);
                }
                break;
            case "blockquote":
                WriteBlocks(sb, content, prefix + "> ");
                break;
            case "callout":
                var tone = ((string?)node["attrs"]?["tone"] ?? "note").ToUpperInvariant();
                Line(sb, prefix, $"> [!{tone}]");
                WriteBlocks(sb, content, prefix + "> ");
                break;
            case "codeBlock":
                Line(sb, prefix, "```" + ((string?)node["attrs"]?["language"] ?? string.Empty));
                foreach (var l in PlainInline(content).Split('\n')) Line(sb, prefix, l);
                Line(sb, prefix, "```");
                break;
            case "horizontalRule":
                Line(sb, prefix, "---");
                break;
            case "table":
                WriteTable(sb, content, prefix);
                break;
            case "image":
                var src = (string?)node["attrs"]?["src"] ?? string.Empty;
                var alt = (string?)node["attrs"]?["alt"] ?? "picture";
                Line(sb, prefix, src.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || src.Length == 0 ? $"[{alt}: a picture on the page]" : $"![{alt}]({src})");
                break;
            default:
                if (content != null && content.OfType<JsonObject>().Any(n => (string?)n["type"] == "text"))
                    Line(sb, prefix, InlineMarkdown(content, hardBreaks: false));
                else
                    WriteBlocks(sb, content, prefix);
                break;
        }
    }

    private static void WriteListItem(StringBuilder sb, JsonObject item, string prefix, string marker)
    {
        var parts = (item["content"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var head = parts.FirstOrDefault();
        var rest = parts.Skip(1).ToList();
        var text = head != null && (string?)head["type"] == "paragraph" ? InlineMarkdown(head["content"] as JsonArray, hardBreaks: false) : string.Empty;
        if (head != null && (string?)head["type"] != "paragraph") rest.Insert(0, head);
        Line(sb, prefix, marker + text);
        var inner = prefix + "    ";
        foreach (var block in rest) WriteBlock(sb, block, inner);
    }

    private static void WriteTable(StringBuilder sb, JsonArray? rows, string prefix)
    {
        var list = rows?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        if (list.Count == 0) return;
        var cells = list.Select(r => (r["content"] as JsonArray)?.OfType<JsonObject>()
            .Select(c => string.Join(" ", (c["content"] as JsonArray)?.OfType<JsonObject>().Select(p => InlineMarkdown(p["content"] as JsonArray, hardBreaks: false)) ?? Enumerable.Empty<string>())
                .Replace("|", "\\|").Trim())
            .ToList() ?? new List<string>()).ToList();
        var cols = cells.Max(r => r.Count);
        string RowText(List<string> r) => "| " + string.Join(" | ", Enumerable.Range(0, cols).Select(c => c < r.Count ? r[c] : string.Empty)) + " |";
        Line(sb, prefix, RowText(cells[0]));
        Line(sb, prefix, "| " + string.Join(" | ", Enumerable.Repeat("---", cols)) + " |");
        foreach (var r in cells.Skip(1)) Line(sb, prefix, RowText(r));
    }

    private static string PlainInline(JsonArray? content) =>
        string.Concat(content?.OfType<JsonObject>().Select(n => (string?)n["type"] == "hardBreak" ? "\n" : (string?)n["text"] ?? string.Empty) ?? Enumerable.Empty<string>());

    private static string InlineMarkdown(JsonArray? content, bool hardBreaks)
    {
        if (content == null) return string.Empty;
        var sb = new StringBuilder();
        foreach (var n in content.OfType<JsonObject>())
        {
            var type = (string?)n["type"];
            if (type == "hardBreak") { sb.Append(hardBreaks ? "  \n" : " "); continue; }
            if (type != "text") continue;
            var text = (string?)n["text"] ?? string.Empty;
            var marks = (n["marks"] as JsonArray)?.OfType<JsonObject>().Select(m => (string?)m["type"]).ToHashSet() ?? new HashSet<string?>();
            var href = (string?)(n["marks"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(m => (string?)m["type"] == "link")?["attrs"]?["href"];

            var body = marks.Contains("code") ? "`" + text.Replace("`", "'") + "`" : Escape(text);
            // Emphasis cannot start or end on a space, so the spaces go outside the markers.
            var lead = body.Length - body.TrimStart().Length;
            var trail = body.Length - body.TrimEnd().Length;
            var core = body.Trim();
            if (core.Length == 0) { sb.Append(body); continue; }
            if (marks.Contains("strike")) core = "~~" + core + "~~";
            if (marks.Contains("italic")) core = "*" + core + "*";
            if (marks.Contains("bold")) core = "**" + core + "**";
            if (href != null) core = "[" + core + "](" + href + ")";
            sb.Append(' ', lead).Append(core).Append(' ', trail);
        }
        return sb.ToString();
    }

    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var k = 0; k < text.Length; k++)
        {
            var c = text[k];
            var wordInside = c == '_' && k > 0 && char.IsLetterOrDigit(text[k - 1]) && k + 1 < text.Length && char.IsLetterOrDigit(text[k + 1]);
            if ((c == '*' || c == '`' || c == '[' || c == ']' || c == '\\' || (c == '_' && !wordInside) || (c == '~' && k + 1 < text.Length && text[k + 1] == '~'))) sb.Append('\\');
            sb.Append(c);
        }
        var s = sb.ToString();
        // A line that would read as a heading, list or quote keeps its marker as text.
        var number = Regex.Match(s, @"^(\d+)([.)]\s)");
        if (number.Success) s = number.Groups[1].Value + "\\" + s.Substring(number.Groups[1].Length);
        else if (Regex.IsMatch(s, @"^(#{1,6}\s|>|[-+]\s)")) s = "\\" + s;
        return s;
    }

    // ── plain text (for search) ─────────────────────────────────────────────────────────────────

    /// <summary>The page as plain text, one line per block, like the editor's getText: what Docs search reads.</summary>
    public static string PlainText(JsonObject page)
    {
        var lines = new List<string>();
        void Walk(JsonNode? node)
        {
            if (node is not JsonObject o) return;
            var content = o["content"] as JsonArray;
            var type = (string?)o["type"];
            if (type is "paragraph" or "heading" or "codeBlock")
            {
                lines.Add(PlainInline(content));
                return;
            }
            if (content != null) foreach (var c in content) Walk(c);
        }
        Walk(page);
        return string.Join("\n", lines);
    }
}
