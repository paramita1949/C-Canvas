using System.Collections.Generic;
using System.Linq;
using ImageColorChanger.Database.Models;

namespace ImageColorChanger.UI.Modules
{
    public static class TextProjectTreeSynchronizer
    {
        /// <summary>Replace only text-project roots; IDs, not labels, define identity. Preserve other modules and selection.</summary>
        public static void Synchronize(IList<ProjectTreeItem> tree, IEnumerable<TextProject> projects)
        {
            var existing = tree.Where(n => n.Type == TreeItemType.TextProject).GroupBy(n => n.Id)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(n => n.IsSelected).First());
            var desired = projects.GroupBy(p => p.Id).Select(g => g.First()).Select(project =>
            {
                if (!existing.TryGetValue(project.Id, out var node)) node = new ProjectTreeItem
                { Id = project.Id, Type = TreeItemType.TextProject, Icon = "FileDocument", IconKind = "FileDocument", IconColor = "#2196F3" };
                node.Name = project.Name; return node;
            }).ToArray();
            for (int i = tree.Count - 1; i >= 0; i--) if (tree[i].Type == TreeItemType.TextProject) tree.RemoveAt(i);
            foreach (var node in desired) tree.Add(node);
        }
    }
}
