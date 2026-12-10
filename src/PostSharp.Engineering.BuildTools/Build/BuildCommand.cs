// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using JetBrains.Annotations;
using Microsoft.Extensions.FileSystemGlobbing;
using PostSharp.Engineering.BuildTools.Build.Files;
using PostSharp.Engineering.BuildTools.Build.Files.NuGet;
using PostSharp.Engineering.BuildTools.Build.Model;
using PostSharp.Engineering.BuildTools.Build.Testing;
using PostSharp.Engineering.BuildTools.Dependencies.Model;
using PostSharp.Engineering.BuildTools.Tools.TeamCity;
using PostSharp.Engineering.BuildTools.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace PostSharp.Engineering.BuildTools.Build
{
    /// <summary>
    /// Builds the product.
    /// </summary>
    [UsedImplicitly]
    internal class BuildCommand : BaseCommand<BuildSettings>
    {
        /// <summary>
        /// Gets the arguments of <c>Build.ps1</c> that build a local dependency during a recursive build.
        /// </summary>
        /// <remarks>
        /// The dependency inherits the environment of this process, so <c>ENG_MSBUILD_MT</c> reaches it without an argument.
        /// The <c>--mt</c> argument is still required when the command line, and not the environment variable, enabled the
        /// multithreaded mode.
        /// </remarks>
        internal static string GetDependencyBuildArguments( BuildSettings settings, DateTime dateTag )
        {
            var arguments =
                $"build --recursive --if-older={dateTag.ToBinary()} -c {settings.BuildConfiguration.ToString().ToLowerInvariant()} --nologo";

            return settings.MultiThreaded ? arguments + " --mt" : arguments;
        }

        protected override bool ExecuteCore( BuildContext context, BuildSettings settings )
        {
            if ( context.Product.TestOnBuild )
            {
                context.Console.WriteWarning( "'test' command executed instead." );

                return TestCommand.Execute( context, settings );
            }
            else
            {
                return Execute( context, settings );
            }
        }

        /// <summary>
        /// Reports an error when the product does not support building the configuration (<see cref="BuildConfigurationInfo.SupportsBuild"/>).
        /// </summary>
        internal static bool CheckSupportsBuild( BuildContext context, BuildConfiguration configuration )
        {
            if ( context.Product.Configurations[configuration].SupportsBuild )
            {
                return true;
            }

            context.Console.WriteError(
                $"The {configuration} configuration of {context.Product.ProductName} cannot be built: its build configuration on the build server "
                + "produces it otherwise (CustomBuildConfiguration). See SupportsBuild in the product definition." );

            return false;
        }

        public static bool Execute( BuildContext context, BuildSettings settings )
        {
            var product = context.Product;
            var configuration = settings.BuildConfiguration;
            var buildConfigurationInfo = product.Configurations[configuration];

            if ( !CheckSupportsBuild( context, configuration ) )
            {
                return false;
            }

            // The solutions are selected before the build is prepared, so that an unknown solution fails at once.
            if ( !SolutionSelection.TryGetSolutions( context, settings, out var solutionsToBuild ) )
            {
                return false;
            }

            // A Public build is deployed, so it must produce every artifact of the product.
            if ( settings.LastSolution != null && configuration == BuildConfiguration.Public )
            {
                context.Console.WriteError( "The --to option cannot be used in the Public configuration, which builds every solution." );

                return false;
            }

            // Skip if we have a date tag and a fresh build.
            DateTime dateTag;

            if ( settings.DateTag != null )
            {
                dateTag = DateTime.FromBinary( settings.DateTag.Value );
                var propsFile = ArtifactManifestFile.GetPath( context, settings.BuildConfiguration );

                if ( !File.Exists( propsFile ) || File.GetLastWriteTime( propsFile ) > dateTag )
                {
                    context.Console.WriteMessage( "There is already a fresh build." );

                    return true;
                }
            }
            else
            {
                dateTag = DateTime.Now;
            }

            // Build dependencies.
            DependenciesConfigurationFile? dependenciesOverrideFile;

            if ( !settings.NoDependencies )
            {
                if ( !PrepareCommand.Execute( context, settings, out dependenciesOverrideFile ) )
                {
                    return false;
                }
            }
            else
            {
                // Read the resolved dependencies.
                if ( !DependenciesConfigurationFile.TryLoad( context, settings, configuration, out dependenciesOverrideFile ) )
                {
                    return false;
                }
            }

            // If we have a recursive build, build local dependencies.
            if ( settings.Recursive )
            {
                foreach ( var dependency in dependenciesOverrideFile.Dependencies )
                {
                    if ( dependency.Value.SourceKind == DependencySourceKind.Local )
                    {
                        if ( context.Product.TryGetDependencyDefinition( dependency.Key, out var dependencyDefinition )
                             && dependencyDefinition.ExcludeFromRecursiveBuild )
                        {
                            continue;
                        }

                        context.Console.WriteHeading( $"Build dependency {dependency.Key}" );

                        var dependencyDirectory = Path.GetDirectoryName( dependency.Value.VersionFile! )!;

                        var buildFile = Path.Combine( dependencyDirectory, "Build.ps1" );

                        if ( !File.Exists( buildFile ) )
                        {
                            context.Console.WriteError( $"Cannot find '{buildFile}'." );

                            return false;
                        }

                        if ( !ToolInvocationHelper.InvokePowershell(
                                context.Console,
                                buildFile,
                                GetDependencyBuildArguments( settings, dateTag ),
                                dependencyDirectory ) )
                        {
                            context.Console.WriteError( $"Cannot build the dependency {dependency.Key}." );

                            return false;
                        }
                    }
                }
            }

            // Delete the root import file in the repo because the presence of this file means a successful build.
            ImportFile.Delete( context );

            // We have to read the version from the file we have generated - using MSBuild, because it contains properties.
            var buildInfo = BuildArguments.ReadFromArtifactManifest( context, settings.BuildConfiguration );

            var privateArtifactsDirectory = product.GetPrivateArtifactsAbsoluteDirectory( context, settings.BuildConfiguration );

            // Build solutions.
            var solutionSettings = TestArchives.AddBuildProperties( product, settings, TeamCityHelper.IsTeamCityBuild( settings ) );

            foreach ( var solution in solutionsToBuild )
            {
                if ( settings.IncludeTests || !solution.IsTestOnly )
                {
                    context.Console.WriteHeading( $"Building {solution.Name} ({settings.BuildConfiguration} configuration)" );

                    if ( !settings.NoRestore )
                    {
                        if ( !solution.Restore( context, settings ) )
                        {
                            return false;
                        }
                    }

                    var buildMethod = solution.GetBuildMethod();

                    if ( !solution.Execute( context, solutionSettings, buildMethod ) )
                    {
                        return false;
                    }

                    context.Console.WriteSuccess( $"Building {solution.Name} was successful." );
                }
            }

            var publicArtifactsDirectory = product.GetPublicArtifactsAbsoluteDirectory( context );

            // The archives and their packages are compared with the list only when this build wrote them: the command line can
            // turn it off. A partial build does not write the archives of the solutions it skips.
            if ( !settings.IsPartialBuild
                 && solutionSettings.Properties.TryGetValue( "PublishTestArchive", out var publishTestArchive )
                 && bool.TryParse( publishTestArchive, out var isPublishingTestArchives )
                 && isPublishingTestArchives
                 && !TestArchives.Verify( context, settings.BuildConfiguration ) )
            {
                return false;
            }

            // Allow for some customization before we create the zip file and copy to the public directory.
            var eventArgs = new BuildCompletedEventArgs( context, settings, buildInfo, privateArtifactsDirectory, publicArtifactsDirectory );
            product.OnBuildCompleted( eventArgs );

            if ( eventArgs.IsFailed )
            {
                return false;
            }

            // Check that the build produced the expected artifacts.
            var allPublicArtifacts = product.PublicArtifacts.Append( buildConfigurationInfo.PublicArtifacts );
            var allPrivateArtifacts = product.PrivateArtifacts.Append( buildConfigurationInfo.PrivateArtifacts );
            var allArtifacts = allPrivateArtifacts.Append( allPublicArtifacts );

            // The artifacts are declared for the whole product, not for each solution, so a partial build cannot verify them.
            if ( settings.LastSolution != null )
            {
                context.Console.WriteWarning( "The artifacts are not verified, because the --to option skips some solutions." );
            }
            else if ( !allArtifacts.Verify( context, privateArtifactsDirectory, buildInfo ) )
            {
                return false;
            }

            // Zipping internal artifacts.
            void CreateZip( string directory )
            {
                if ( settings.CreateZip )
                {
                    var zipFile = Path.Combine( directory, $"{product.ProductName}-{buildInfo.PackageVersion}.zip" );

                    context.Console.WriteMessage( $"Creating '{zipFile}'." );
                    var tempFile = Path.Combine( Path.GetTempPath(), Guid.NewGuid() + ".zip" );

                    ZipFile.CreateFromDirectory(
                        directory,
                        tempFile,
                        CompressionLevel.Optimal,
                        false );

                    File.Move( tempFile, zipFile );
                }
            }

            CreateZip( privateArtifactsDirectory );

            // Copy public artifacts to the publish directory.
            if ( !Directory.Exists( publicArtifactsDirectory ) )
            {
                Directory.CreateDirectory( publicArtifactsDirectory );
            }

            void CreateEmptyPublicDirectory()
            {
                // We have to create an empty file, otherwise TeamCity will complain that
                // artifacts are missing.
                var emptyFile = Path.Combine( publicArtifactsDirectory, ".empty" );

                File.WriteAllText( emptyFile, "This file is intentionally empty." );
            }

            if ( allPublicArtifacts.IsEmpty )
            {
                context.Console.WriteMessage( "Do not prepare public artifacts because there is none." );
                CreateEmptyPublicDirectory();
            }
            else if ( settings.BuildConfiguration != BuildConfiguration.Public )
            {
                context.Console.WriteMessage( "Do not prepare public artifacts because this is not a public build" );
                CreateEmptyPublicDirectory();
            }
            else
            {
                // Copy artifacts.
                context.Console.WriteHeading( "Copying public artifacts" );
                var filePatternMatches = new List<FilePatternMatch>();

                allPublicArtifacts.TryGetFiles( privateArtifactsDirectory, buildInfo, filePatternMatches );
                IEnumerable<string> files = filePatternMatches.Select( m => m.Path ).ToArray();

                // Automatically include respective symbol NuGet packages.
                files = files.Concat(
                    files.Where( f => f.EndsWith( ".nupkg", StringComparison.OrdinalIgnoreCase ) )
                        .Select( f => f[..^".nupkg".Length] + ".snupkg" )
                        .Where( f => File.Exists( Path.Combine( privateArtifactsDirectory, f ) ) ) );

                foreach ( var file in files )
                {
                    var targetFile = Path.Combine( publicArtifactsDirectory, Path.GetFileName( file ) );

                    context.Console.WriteMessage( file );
                    File.Copy( Path.Combine( privateArtifactsDirectory, file ), targetFile, true );
                }

                if ( buildConfigurationInfo.RequiresSigning && !settings.NoSign )
                {
                    context.Console.WriteHeading( "Signing artifacts" );

                    // Shared with the 'sign' command, so that a product whose public build is a configuration of its
                    // own signs exactly the way the standard build does.
                    if ( !ArtifactSigner.TrySign( context, publicArtifactsDirectory, ArtifactSigner.DefaultFilters ) )
                    {
                        return false;
                    }

                    // Zipping public artifacts.
                    CreateZip( publicArtifactsDirectory );

                    context.Console.WriteSuccess( "Signing artifacts was successful." );
                }
            }

            // Create the consolidate directory.
            if ( settings.CreateConsolidatedDirectory )
            {
                context.Console.WriteHeading( "Creating the consolidated directory" );

                var consolidatedDirectory = Path.Combine(
                    context.RepoDirectory,
                    "artifacts",
                    "consolidated",
                    configuration.ToString().ToLowerInvariant() );

                if ( Directory.Exists( consolidatedDirectory ) )
                {
                    Directory.Delete( consolidatedDirectory, true );
                }

                Directory.CreateDirectory( consolidatedDirectory );

                context.Console.WriteMessage( $"Creating '{consolidatedDirectory}'." );

                // Copy dependencies.

                foreach ( var dependency in dependenciesOverrideFile.Dependencies )
                {
                    if ( dependency.Value.VersionFile != null )
                    {
                        var versionDocument = XDocument.Load( dependency.Value.VersionFile );
                        var import = versionDocument.Root!.Element( "Import" )?.Attribute( "Project" )?.Value;

                        string importDirectory;

                        if ( import == null )
                        {
                            importDirectory = Path.GetDirectoryName( dependency.Value.VersionFile )!;
                        }
                        else
                        {
                            importDirectory = Path.GetDirectoryName( Path.Combine( Path.GetDirectoryName( dependency.Value.VersionFile )!, import ) )!;
                        }

                        CopyPackages( importDirectory );
                    }
                }

                // Copy current repo.
                CopyPackages( privateArtifactsDirectory );

                void CopyPackages( string directory )
                {
                    foreach ( var file in Directory.GetFiles( directory, "*.nupkg" ).Concat( Directory.GetFiles( directory, "*.snupkg" ) ) )
                    {
                        File.Copy( file, Path.Combine( consolidatedDirectory, Path.GetFileName( file ) ), true );
                    }
                }
            }

            // Generate nuget.restored.config for TeamCity artifact restoration scenario.
            if ( !NuGetConfigFile.TryWriteRestoredArtifacts( context, dependenciesOverrideFile, configuration ) )
            {
                return false;
            }

            // Writing the import file at the end of the build so it gets only written if the build was successful.
            ImportFile.Write( context, configuration );

            product.OnArtifactsPrepared( eventArgs );

            var builtPart = settings.SolutionId != null ? solutionsToBuild[0].Name
                : settings.LastSolution != null ? $"{product.ProductName} up to {solutionsToBuild[^1].Name}"
                : $"the whole {product.ProductName} product";

            context.Console.WriteSuccess( $"Building {builtPart} was successful. Package version: {buildInfo.PackageVersion}." );

            return true;
        }
    }
}