using System;
using System.Collections.Generic;
using System.Linq;
using Masuit.Tools.Models;
using Xunit;

namespace Masuit.Tools.Abstractions.Test.Tree;

public class TreeTest
{
    [Fact]
    public void ToTree_PromotesNodesWithMissingParentsAndKeepsDescendants()
    {
        List<MyClass> list = new()
        {
            new() { Id = 233, ParentId = 231 },
            new() { Id = 227, ParentId = 225 },
            new() { Id = 225, ParentId = 181 },
            new() { Id = 185, ParentId = 179 },
            new() { Id = 5 },
            new() { Id = 27 }
        };
        list[2].Parent = new MyClass { Id = 181 };

        var tree = list.ToTree();

        Assert.Equal(new[] { 233, 225, 185, 5, 27 }, tree.Select(x => x.Id));
        var parent = tree.Single(x => x.Id == 225);
        Assert.Null(parent.Parent);
        Assert.Same(list[1], Assert.Single(parent.Children));
        Assert.Same(parent, list[1].Parent);
        Assert.Equal(list.Count, tree.Flatten().Count());
    }

    [Fact]
    public void ToTree_WithExplicitRootValue_DoesNotPromoteOtherOrphans()
    {
        List<MyClass> list = new()
        {
            new() { Id = 1, ParentId = 10 },
            new() { Id = 2, ParentId = 1 },
            new() { Id = 3, ParentId = 20 }
        };

        var tree = list.ToTree<MyClass, int>(10);

        Assert.Same(list[0], Assert.Single(tree));
        Assert.Same(list[1], Assert.Single(tree[0].Children));
    }

    [Fact]
    public void ToTree_NullableParent_DoesNotAttachNullToZeroId()
    {
        List<MyClass> list = new()
        {
            new() { Id = 0 },
            new() { Id = 1, ParentId = 0 },
            new() { Id = 2 }
        };

        var tree = list.ToTree();

        Assert.Equal(new[] { 0, 2 }, tree.Select(x => x.Id));
        Assert.Same(list[1], Assert.Single(tree[0].Children));
    }

    [Fact]
    public void ToTree_WithZeroRootValue_DoesNotAttachRootToItself()
    {
        List<MyClass> list = new()
        {
            new() { Id = 0, ParentId = 0 },
            new() { Id = 1, ParentId = 0 }
        };

        var tree = list.ToTree<MyClass, int>(0);

        Assert.Equal(2, tree.Count);
        Assert.All(tree, node => Assert.Empty(node.Children));
    }

    [Fact]
    public void ToTree_StringIds_PromotesMissingParents()
    {
        List<MyClass2> list = new()
        {
            new() { Id = "child", ParentId = "parent" },
            new() { Id = "parent", ParentId = "missing" },
            new() { Id = "root", ParentId = "" }
        };
        list[1].Parent = new MyClass2 { Id = "missing" };

        var tree = list.ToTree();

        Assert.Equal(new[] { "parent", "root" }, tree.Select(x => x.Id));
        Assert.Null(tree[0].Parent);
        Assert.Same(list[0], Assert.Single(tree[0].Children));
        Assert.Same(tree[0], list[0].Parent);
    }

    [Fact]
    public void ToTree_StringIds_WithExplicitRootValue_DoesNotPromoteOtherOrphans()
    {
        List<MyClass2> list = new()
        {
            new() { Id = "root", ParentId = "selected" },
            new() { Id = "child", ParentId = "root" },
            new() { Id = "other", ParentId = "missing" }
        };

        var tree = list.ToTree("selected");

        Assert.Same(list[0], Assert.Single(tree));
        Assert.Same(list[1], Assert.Single(tree[0].Children));
    }

    [Fact]
    public void ToTree_WithSelectors_PromotesMissingParents()
    {
        List<MyClass> list = new()
        {
            new() { Id = 2, ParentId = 1 },
            new() { Id = 1, ParentId = 99 }
        };

        var tree = list.ToTree(x => x.Id, x => x.ParentId);

        Assert.Same(list[1], Assert.Single(tree));
        Assert.Same(list[0], Assert.Single(tree[0].Children));
    }

    [Fact]
    public void ToTree_WithNonNullableSelectors_PromotesMissingParents()
    {
        List<NonNullableTreeNode> list = new()
        {
            new() { Id = 2, ParentId = 1 },
            new() { Id = 1, ParentId = 99 }
        };

        var tree = list.ToTree(x => x.Id, x => x.ParentId);

        Assert.Same(list[1], Assert.Single(tree));
        Assert.Same(list[0], Assert.Single(tree[0].Children));
    }

    [Fact]
    public void ToTree_WithNonNullableSelectors_RespectsExplicitRootValue()
    {
        List<NonNullableTreeNode> list = new()
        {
            new() { Id = 1, ParentId = 10 },
            new() { Id = 2, ParentId = 1 },
            new() { Id = 3, ParentId = 20 }
        };

        var tree = list.ToTree(x => x.Id, x => x.ParentId, 10);

        Assert.Same(list[0], Assert.Single(tree));
        Assert.Same(list[1], Assert.Single(tree[0].Children));
    }

    [Fact]
    public void Can_BuildTree()
    {
        // arrange
        List<MyClass> list = new()
        {
            new MyClass
            {
                Name = "Root",
                Id = 1
            },
            new MyClass
            {
                Name = "Root",
                Id = 20000
            }
        };
        for (int i = 2; i < 1500; i++)
        {
            list.Add(new MyClass
            {
                Name = $"这是第{i}个子节点",
                Id = i,
                ParentId = i - 1
            });
        }

        for (int i = 20001; i < 40000; i++)
        {
            list.Add(new MyClass
            {
                Name = $"这是第{i}个子节点",
                Id = i,
                ParentId = i - 1
            });
        }

        // act
        List<MyClass> tree = list.ToTree();

        // assert
        Assert.Equal(tree[0].Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Id, 8);
        Assert.Equal(tree.Count, 2);
        Assert.Equal(tree[0].AllChildren().Count, 1498);
        List<MyClass> a = tree.Filter(c => c.Id == 39999).ToList();
        Assert.Equal(a[0].Id, 39999);
        List<MyClass> raw = tree.Flatten(c => c.Children).ToList();
        Assert.Equal(raw.Count, list.Count);
        List<MyClass> allParent = a[0].AllParent();
        Assert.Equal(allParent[0].AllChildren().Count, 19999);
        Assert.Equal(a[0].Root(), list[1]);
        Assert.StartsWith("Root", a[0].Path());
        Assert.Equal(a[0].Level(), 20000);
        Assert.True(tree[0].IsRoot());
        Assert.True(list[1499].IsLeaf());
    }

    [Fact]
    public void Can_BuildTree2()
    {
        // arrange
        List<MyClass2> list = new()
        {
            new MyClass2
            {
                Name = "Root",
                Id = "1"
            },
            new MyClass2
            {
                Name = "Root",
                Id = "20000"
            }
        };
        for (int i = 2; i < 1500; i++)
        {
            list.Add(new MyClass2
            {
                Name = $"这是第{i}个子节点",
                Id = i.ToString(),
                ParentId = (i - 1).ToString()
            });
        }

        for (int i = 20001; i < 40000; i++)
        {
            list.Add(new MyClass2
            {
                Name = $"这是第{i}个子节点",
                Id = i.ToString(),
                ParentId = (i - 1).ToString()
            });
        }

        // act
        List<MyClass2> tree = list.ToTree();

        // assert
        Assert.Equal(tree[0].Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Children.FirstOrDefault().Id, "8");
        Assert.Equal(tree.Count, 2);
        Assert.Equal(tree[0].AllChildren().Count, 1498);
        List<MyClass2> a = tree.Filter(c => c.Id == "39999").ToList();
        Assert.Equal(a[0].Id, "39999");
        List<MyClass2> raw = tree.Flatten().ToList();
        Assert.Equal(raw.Count, list.Count);
        List<MyClass2> allParent = a[0].AllParent();
        Assert.Equal(allParent[0].AllChildren().Count, 19999);
        Assert.Equal(a[0].Root(), list[1]);
        Assert.StartsWith("Root", a[0].Path());
        Assert.Equal(a[0].Level(), 20000);
        Assert.True(tree[0].IsRoot());
        Assert.True(list[1499].IsLeaf());
    }

    [Fact]
    public void Can_BuildTree3()
    {
        // 0-1-3
        //    -4-5
        //  -2
        MyClass3 tree0 = new()
        {
            Id = 0,
            ParentId = -1,
        };
        MyClass3 tree1 = new()
        {
            Id = 1,
            ParentId = 0,
        };
        MyClass3 tree2 = new()
        {
            Id = 2,
            ParentId = 0,
        };
        MyClass3 tree3 = new()
        {
            Id = 3,
            ParentId = 1,
        };
        MyClass3 tree4 = new()
        {
            Id = 4,
            ParentId = 1,
        };
        MyClass3 tree5 = new()
        {
            Id = 5,
            ParentId = 4,
        };

        // 准备数据
        List<MyClass3> list = new() { tree0, tree1, tree2, tree3, tree4, tree5 };

        // 执行
        List<Tree<MyClass3>> nodes = list.ToTreeGeneral(c => c.Id, c => c.ParentId);
        var count = nodes.Flatten().Count();
        //验证
        Assert.NotNull(nodes);
        Assert.Equal(5, count);  // 错误，返回的节点数为 2
    }
}

internal class MyClass : ITree<MyClass>, ITreeEntity<MyClass, int>
{
    /// <summary>
    /// 父节点
    /// </summary>
    public MyClass Parent { get; set; }

    /// <summary>
    /// 子级
    /// </summary>
    public ICollection<MyClass> Children { get; set; }

    /// <summary>
    /// 名字
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// 主键id
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// 父级id
    /// </summary>
    public int? ParentId { get; set; }

    public override bool Equals(object obj)
    {
        if (obj is MyClass m)
        {
            return m.Id == Id;
        }
        return false;
    }
}

internal class MyClass2 : ITree<MyClass2>, ITreeEntity<MyClass2>
{
    /// <summary>
    /// 父节点
    /// </summary>
    public MyClass2 Parent { get; set; }

    /// <summary>
    /// 子级
    /// </summary>
    public ICollection<MyClass2> Children { get; set; }

    /// <summary>
    /// 名字
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// 主键id
    /// </summary>
    public string Id { get; set; }

    /// <summary>
    /// 父级id
    /// </summary>
    public string ParentId { get; set; }
}

internal record MyClass3
{
    public long Id { get; set; }

    public long ParentId { get; set; }
}

internal class NonNullableTreeNode : ITreeParent<NonNullableTreeNode>, ITreeChildren<NonNullableTreeNode>
{
    public int Id { get; set; }
    public int ParentId { get; set; }
    public NonNullableTreeNode Parent { get; set; }
    public ICollection<NonNullableTreeNode> Children { get; set; }
}