// -----------------------------------------------------------------------
// <copyright file="SharedFrontendTests.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.InteropServices;

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Clang;
using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.FileSystem;
using TedToolkit.RoslynHelper;

namespace TedToolkit.CppBindings.Generator.Tests;

/// <summary>
/// Verifies the provider-neutral Clang frontend, semantic profile factories, CMake quoting,
/// and vcpkg metadata helpers owned by Shared.
/// </summary>
internal sealed class SharedFrontendTests
{
    /// <summary>
    /// Verifies the shared Clang frontend projects a C++ record, UTF-8 string, intrusive handle,
    /// and MSVC STL typedefs without any provider-specific generator code.
    /// </summary>
    /// <returns>A task representing the assertions.</returns>
    [Test]
    public async Task Should_project_generic_cpp_records_through_shared_clang_frontend_Async()
    {
        const string Source = """
            namespace demo
            {
                struct RefBase { };
                template<typename T> struct smart_ptr { T* Ptr; };

                struct Widget : RefBase
                {
                    int Id;
                    void SetLabel(const char* label) noexcept;
                    smart_ptr<RefBase> Owner() const noexcept;
                };
            }
            template struct demo::smart_ptr<demo::RefBase>;
            """;

        using var parsed = ClangTranslationUnitParser.Parse(
            "demo.cpp",
            Source,
            ["-std=c++20", "-x", "c++",]);
        var demoNamespace = parsed.Unit.TranslationUnitDecl.CursorChildren
            .OfType<NamespaceDecl>()
            .Single(static ns => ns.Name == "demo");
        var widgetDecl = demoNamespace.CursorChildren
            .OfType<CXXRecordDecl>()
            .Single(static record => record.Name == "Widget");

        var resolver = new ClangTypeResolver(
        [
            new IntrusiveHandleTypeRule(["demo::smart_ptr<",], "global::Demo.Borrowed"),
            new Utf8StringTypeRule(),
        ]);
        var builder = new ClangRecordModelBuilder(
            resolver,
            new ClangRecordPolicy()
            {
                IntrusiveHandlePrefixes = ["demo::smart_ptr<",],
                IntrusiveRootCppTypeName = "demo::RefBase",
            });

        var widget = builder.Add(widgetDecl);

        await Assert.That(widget.UsesIntrusiveReferenceCounting).IsTrue();
        await Assert.That(widget.MethodModels.Single(static method => method.MethodName == "SetLabel")
            .Parameters.Single().Type.CSharpPublicType.ToCode())
            .IsEqualTo("global::System.ReadOnlySpan<byte>");
        await Assert.That(widget.MethodModels.Single(static method => method.MethodName == "Owner")
            .ReturnType.CSharpPublicType.ToCode())
            .IsEqualTo("global::Demo.Borrowed<demo_RefBase>");
    }

    /// <summary>
    /// Verifies reusable semantic profile factories, supplemental source helpers, CMake quoting,
    /// and vcpkg status/triplet resolution work provider-neutrally.
    /// </summary>
    /// <returns>A task representing the assertions.</returns>
    [Test]
    public async Task Should_provide_reusable_semantic_source_cmake_and_vcpkg_helpers_Async()
    {
        var engine = BindingSemanticProfiles.Create();
        await Assert.That(engine.Emit(BindingSemanticProfiles.ManagedSourceStem, "ns::Type"))
            .IsEqualTo("ns_Type");
        await Assert.That(engine.AdmitLayout(new("ns::Type", 16, 8)).IsAdmitted).IsTrue();
        await Assert.That(engine.AdmitLayout(new("ns::Type", 16, 16)).IsAdmitted).IsFalse();
        await Assert.That(engine.AdmitTemplate(new("ns::Box", ["int",], true)).IsAdmitted).IsTrue();
        await Assert.That(engine.AdmitTemplate(new("ns::Box", ["T",], false)).IsAdmitted).IsFalse();

        var jsonSource = BindingSourceDefinition.FromJson("info.json", new { Name = "demo", });
        var writer = new StringWriter();
        await using (writer.ConfigureAwait(false))
        {
            await jsonSource.RenderAsync(writer, CancellationToken.None).ConfigureAwait(false);
            await Assert.That(writer.ToString()).Contains("\"Name\": \"demo\"");
        }

        await Assert.That(BindingCMakeProjectEmitter.QuoteArgument(@"C:\dir\sub"))
            .IsEqualTo("[=[C:/dir/sub]=]");
        await Assert.That(BindingCMakeProjectEmitter.QuoteArgument("a]=]b", normalizePathSeparators: false))
            .IsEqualTo("[==[a]=]b]==]");

        var cmakeWithIdentity = BindingCMakeProjectEmitter.CreateNativeProject(new(
            "DemoProj",
            "demo_lib",
            20,
            [new("demo", "CONFIG REQUIRED", new Version(1, 2, 3)),],
            linkLibraries: ["demo::demo",]) { RecordCompilerIdentity = true, });
        var cmakeWriter = new StringWriter();
        await using (cmakeWriter.ConfigureAwait(false))
        {
            await cmakeWithIdentity.RenderAsync(["Demo.cpp",], cmakeWriter, CancellationToken.None)
                .ConfigureAwait(false);
            var rendered = cmakeWriter.ToString();
            await Assert.That(rendered).Contains("compiler-identity.txt");
            await Assert.That(rendered).Contains("find_package(demo 1.2.3 EXACT CONFIG REQUIRED)");
        }

        await Assert.That(ClangTypeExtensions.IsSupportedBuiltinKind(CXTypeKind.CXType_Int)).IsTrue();
        await Assert.That(ClangTypeExtensions.IsSupportedBuiltinKind(CXTypeKind.CXType_LongDouble)).IsFalse();
        await Assert.That(ClangCursorExtensions.MatchesPrefix("demo::handle<Foo>", ["demo::handle<",])).IsTrue();
        await Assert.That(ClangCursorExtensions.MatchesPrefix("other::handle<Foo>", ["demo::handle<",])).IsFalse();

        await Assert.That(VcpkgTripletResolver.SelectBestTriplet(
                ["arm64-osx", "x64-windows",],
                OSPlatform.Windows,
                Architecture.X64))
            .IsEqualTo("x64-windows");

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var statusDir = Directory.CreateDirectory(Path.Combine(root.FullName, "vcpkg"));
            await File.WriteAllTextAsync(
                Path.Combine(statusDir.FullName, "status"),
                "Package: demo\nVersion: 1.2.3\nPort-Version: 4\nArchitecture: x64-windows\nAbi: abc123\nStatus: install ok installed\n\n")
                .ConfigureAwait(false);
            var status = VcpkgHeaderInventory.ReadPackageStatus(new DirectoryPath(root.FullName), "x64-windows", "demo");
            await Assert.That(status.Version).IsEqualTo("1.2.3");
            await Assert.That(status.FullVersion).IsEqualTo("1.2.3#4");
            await Assert.That(status.Abi).IsEqualTo("abc123");
            await Assert.That(VcpkgHeaderInventory.ReadInstalledPackageVersion(
                    new DirectoryPath(root.FullName), "x64-windows", "demo"))
                .IsEqualTo(new Version(1, 2, 3));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}