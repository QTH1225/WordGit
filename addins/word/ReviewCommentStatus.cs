using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;

namespace WordGit
{
    internal static class ReviewCommentStatus
    {
        private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private const string Word2010 = "http://schemas.microsoft.com/office/word/2010/wordml";
        private const string Word2012 = "http://schemas.microsoft.com/office/word/2012/wordml";

        internal static List<DocumentComment> ReadAll(string path)
        {
            var result = new List<DocumentComment>();
            if (String.IsNullOrEmpty(path) || !File.Exists(path)) return result;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var package = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var commentsPart = package.GetEntry("word/comments.xml");
                    if (commentsPart == null) return result;
                    var comments = ReadXml(commentsPart);
                    var statusPart = package.GetEntry("word/commentsExtended.xml");
                    var status = statusPart != null ? ReadXml(statusPart) : null;
                    var namespaces = new XmlNamespaceManager(comments.NameTable);
                    namespaces.AddNamespace("w", Word);
                    namespaces.AddNamespace("w15", Word2012);
                    var resolvedParaIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (status != null)
                    {
                        foreach (var node in status.SelectNodes("/w15:commentsEx/w15:commentEx", namespaces).Cast<XmlElement>())
                        {
                            if (node.HasAttribute("paraIdParent", Word2012)) continue;
                            var done = node.GetAttribute("done", Word2012);
                            if (done == "1" || done == "true")
                                resolvedParaIds.Add(node.GetAttribute("paraId", Word2012));
                        }
                    }
                    var idx = 0;
                    foreach (var comment in comments.SelectNodes("/w:comments/w:comment", namespaces).Cast<XmlElement>())
                    {
                        idx++;
                        var lastPara = (XmlElement)comment.SelectSingleNode("(.//w:p)[last()]", namespaces);
                        var paraId = lastPara != null ? lastPara.GetAttribute("paraId", Word2010) : "";
                        DateTime parsed;
                        var dateStr = comment.GetAttribute("date", Word);
                        var hasDate = DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed);
                        if (hasDate && parsed.Kind == DateTimeKind.Utc) parsed = parsed.ToLocalTime();
                        result.Add(new DocumentComment
                        {
                            Index = idx,
                            Author = comment.GetAttribute("author", Word),
                            Text = CommentText(comment, namespaces),
                            Date = hasDate ? parsed : default(DateTime),
                            Resolved = paraId.Length > 0 && resolvedParaIds.Contains(paraId)
                        });
                    }
                }
            }
            catch (Exception) { }
            return result;
        }

        // 3-way resolution merge: keeps comments resolved when resolved in both branches, or newly
        // resolved on either branch relative to basis (while respecting an explicit reopen from basis).
        internal static List<DocumentComment> DesiredResolvedForMerge(string basisPath, string targetPath, string incomingPath)
        {
            var basis = ReadAll(basisPath);
            var target = ReadAll(targetPath);
            var incoming = ReadAll(incomingPath);
            var desired = new List<DocumentComment>();
            foreach (var side in new[] { target, incoming })
            {
                var other = ReferenceEquals(side, target) ? incoming : target;
                foreach (var candidate in side)
                {
                    if (!candidate.Resolved) continue;
                    var inOther = FindMatchingXmlComment(other, candidate);
                    var inBasis = FindMatchingXmlComment(basis, candidate);
                    var reopenedInOther = inOther != null && !inOther.Resolved && inBasis != null && inBasis.Resolved;
                    if (reopenedInOther) continue;
                    if (FindMatchingXmlComment(desired, candidate) == null)
                        desired.Add(candidate);
                }
            }
            return desired;
        }

        private static DocumentComment FindMatchingXmlComment(List<DocumentComment> list, DocumentComment target)
        {
            var byText = list.Where(c => c.Author == target.Author &&
                NormalizeText(c.Text ?? "") == NormalizeText(target.Text ?? "")).ToArray();
            if (byText.Length == 1) return byText[0];
            if (byText.Length > 1)
                return byText.FirstOrDefault(c => c.Date == target.Date ||
                    Math.Abs((c.Date.ToUniversalTime() - target.Date.ToUniversalTime()).TotalMinutes) < 2.0);
            return null;
        }

        // The caller supplies a disposable copy of the merge result. Only the comment status part is written.
        internal static int Restore(string path, IEnumerable<DocumentComment> resolved)
        {
            using (var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
            using (var package = new ZipArchive(stream, ZipArchiveMode.Update))
            {
                var commentsPart = package.GetEntry("word/comments.xml");
                var statusPart = package.GetEntry("word/commentsExtended.xml");
                if (commentsPart == null || statusPart == null) return 0;

                var comments = ReadXml(commentsPart);
                var status = ReadXml(statusPart);
                var namespaces = new XmlNamespaceManager(comments.NameTable);
                namespaces.AddNamespace("w", Word);
                namespaces.AddNamespace("w15", Word2012);
                var threads = status.SelectNodes("/w15:commentsEx/w15:commentEx", namespaces).Cast<XmlElement>()
                    .Where(node => !node.HasAttribute("paraIdParent", Word2012))
                    .ToLookup(node => node.GetAttribute("paraId", Word2012), StringComparer.OrdinalIgnoreCase);
                var entries = comments.SelectNodes("/w:comments/w:comment", namespaces).Cast<XmlElement>()
                    .Select(comment => new
                    {
                        Author = comment.GetAttribute("author", Word),
                        Date = comment.GetAttribute("date", Word),
                        Text = CommentText(comment, namespaces),
                        Paragraph = (XmlElement)comment.SelectSingleNode("(.//w:p)[last()]", namespaces)
                    }).ToArray();

                var restored = 0;
                var changed = false;
                foreach (var candidate in resolved)
                {
                    var matches = entries.Where(entry => entry.Author == candidate.Author &&
                        entry.Text == NormalizeText(candidate.Text)).ToArray();
                    if (matches.Length > 1)
                        matches = matches.Where(entry => MatchesDate(entry.Date, candidate.Date)).ToArray();
                    if (matches.Length != 1 || matches[0].Paragraph == null) continue;
                    var paragraphId = matches[0].Paragraph.GetAttribute("paraId", Word2010);
                    if (paragraphId.Length == 0) continue;
                    var found = threads[paragraphId].ToArray();
                    if (found.Length != 1) continue;

                    var thread = found[0];
                    var done = thread.GetAttribute("done", Word2012);
                    if (done != "1" && done != "true")
                    {
                        var attribute = status.CreateAttribute(thread.Prefix, "done", Word2012);
                        attribute.Value = "1";
                        thread.SetAttributeNode(attribute);
                        changed = true;
                    }
                    restored++;
                }

                if (changed)
                {
                    var name = statusPart.FullName;
                    statusPart.Delete();
                    using (var destination = package.CreateEntry(name, CompressionLevel.Optimal).Open())
                        status.Save(destination);
                }
                return restored;
            }
        }

        private static XmlDocument ReadXml(ZipArchiveEntry entry)
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                document.Load(reader);
            return document;
        }

        private static string CommentText(XmlElement comment, XmlNamespaceManager namespaces)
        {
            var paragraphs = comment.SelectNodes(".//w:p", namespaces).Cast<XmlElement>();
            return NormalizeText(string.Join("\n", paragraphs.Select(paragraph => string.Concat(
                paragraph.SelectNodes(".//w:t | .//w:tab | .//w:br | .//w:cr", namespaces).Cast<XmlElement>()
                .Select(node => node.LocalName == "t" ? node.InnerText : node.LocalName == "tab" ? "\t" : "\n")))));
        }

        private static string NormalizeText(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n').Trim();
        }

        private static bool MatchesDate(string text, DateTime value)
        {
            DateTime parsed;
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed) &&
                (parsed == value || (parsed.Kind == DateTimeKind.Utc && parsed.ToLocalTime() == value));
        }
    }
}
