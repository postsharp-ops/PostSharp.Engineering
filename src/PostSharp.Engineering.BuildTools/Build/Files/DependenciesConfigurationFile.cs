// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using PostSharp.Engineering.BuildTools.Build.MSBuild;
using PostSharp.Engineering.BuildTools.Dependencies;
using PostSharp.Engineering.BuildTools.Dependencies.Model;
using PostSharp.Engineering.BuildTools.Tools.TeamCity;
using PostSharp.Engineering.BuildTools.Utilities;
using Spectre.Console;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace PostSharp.Engineering.BuildTools.Build.Files
{
    /// <summary>
    /// Represents the <c>Versions.Debug.g.props</c> file that contains the dependencies as configured by the <c>dependencies set</c> command.
    /// </summary>
    internal sealed class DependenciesConfigurationFile
    {
        private readonly Dictionary<string, DependencySource> _dependencies = new();

        public BuildConfiguration Configuration { get; }

        public IDictionary<string, DependencySource> Dependencies => this._dependencies;

        public string? LocalBuildFile { get; set; }

        public string FilePath { get; }

        public string WslFilePath => this.FilePath.Replace( ".g.props", ".wsl.g.props", StringComparison.Ordinal );

        private DependenciesConfigurationFile( string path, BuildConfiguration configuration )
        {
            this.FilePath = path;
            this.Configuration = configuration;
        }

        /// <summary>
        /// Loads the versions defined in Versions.props based on the Product definition.
        /// </summary>
        /// <param name="context"></param>
        /// <param name="settings"></param>
        /// <returns></returns>
        private bool TryLoadDefaultDependencies(
            BuildContext context,
            CommonCommandSettings settings )
        {
            if ( !VersionFile.TryRead( context, settings, out var versionFile ) )
            {
                return false;
            }

            foreach ( var dependency in versionFile.Dependencies )
            {
                this._dependencies[dependency.Key] = dependency.Value;
            }

            return true;
        }

        public static bool TryLoadDefaultsOnly(
            BuildContext context,
            CommonCommandSettings settings,
            BuildConfiguration configuration,
            [NotNullWhen( true )] out DependenciesConfigurationFile? file )
        {
            var configurationSpecificVersionFilePath = GetPath( context, settings, configuration );

            file = new DependenciesConfigurationFile( configurationSpecificVersionFilePath, configuration );

            if ( !file.TryLoadDefaultDependencies( context, settings ) )
            {
                file = null;

                return false;
            }

            return true;
        }

        public static bool TryLoad(
            BuildContext context,
            CommonCommandSettings settings,
            BuildConfiguration configuration,
            [NotNullWhen( true )] out DependenciesConfigurationFile? file )
        {
            if ( !TryLoadDefaultsOnly( context, settings, configuration, out file ) )
            {
                return false;
            }

            var filePath = file.FilePath;

            if ( !File.Exists( filePath ) )
            {
                return true;
            }

            var product = context.Product;
            var console = context.Console;

            // Override defaults from the version file.
            var document = XDocument.Load( filePath );
            var project = document.Root!;

            var localImport = project.Elements( "Import" )
                .SingleOrDefault( i => i.Attribute( "Label" )?.Value.Equals( "Current", StringComparison.OrdinalIgnoreCase ) ?? false );

            file.LocalBuildFile = localImport?.Attribute( "Project" )?.Value;

            // Verify version.
            var productFamily = project.Element( "PropertyGroup" )?.Element( "ProductFamily" )?.Value;
            var productFamilyVersion = project.Element( "PropertyGroup" )?.Element( "ProductFamilyVersion" )?.Value;

            if ( (productFamily != product.ProductFamily.Name || productFamilyVersion != product.ProductFamily.Version) && !settings.Force )
            {
                console.WriteError(
                    $"The file '{filePath}' was generated for a different version of this repo ({productFamily} {productFamilyVersion}). Clean your repo or use --force." );

                return false;
            }

            // Load dependencies.
            var itemGroup = project.Element( "ItemGroup" );

            if ( itemGroup != null )
            {
                foreach ( var item in itemGroup.Elements() )
                {
                    var name = item.Attribute( "Include" )?.Value;
                    var kindString = item.Element( "Kind" )?.Value;

                    if ( name == null || kindString == null )
                    {
                        console.WriteMessage( $"Invalid dependency file." );

                        continue;
                    }

                    if ( !Enum.TryParse<DependencySourceKind>( kindString, out var kind ) )
                    {
                        console.WriteWarning(
                            $"The dependency kind '{kindString}' defined in '{filePath}' is not supported. Skipping the parsing of this dependency." );

                        continue;
                    }

                    var originString = item.Element( "Origin" )?.Value;

                    if ( originString == null || !Enum.TryParse( originString, out DependencyConfigurationOrigin origin ) )
                    {
                        origin = DependencyConfigurationOrigin.Unknown;
                    }

                    // A direct dependency that is taken from the chain of another dependency is stored as transitive once it
                    // has been resolved from the manifest of that dependency. Its source in the source code stays the
                    // authoritative one: it is resolved from the manifest again on the next fetch, and directly if no
                    // manifest names it any more.
                    if ( origin == DependencyConfigurationOrigin.Transitive
                         && product.TryGetDependency( name, out var declaredDependency )
                         && declaredDependency.ArtifactPickup == DependencyArtifactPickup.FromChain )
                    {
                        continue;
                    }

                    bool TryGetBuildId( out string? versionFile1, out ICiBuildSpec? ciBuildSpec )
                    {
                        var branch = item.Element( "Branch" )?.Value;
                        var buildNumber = item.Element( "BuildNumber" )?.Value;
                        var ciBuildTypeId = item.Element( "CiBuildTypeId" )?.Value;
                        versionFile1 = item.Element( "VersionFile" )?.Value;

                        if ( !string.IsNullOrEmpty( buildNumber ) )
                        {
                            if ( string.IsNullOrEmpty( ciBuildTypeId ) )
                            {
                                console.WriteError( $"The property CiBuildTypeId of dependency {name} is required in '{filePath}'." );

                                ciBuildSpec = null;

                                return false;
                            }

                            ciBuildSpec = new CiBuildId( int.Parse( buildNumber, CultureInfo.InvariantCulture ), ciBuildTypeId );
                        }
                        else if ( !string.IsNullOrEmpty( branch ) )
                        {
                            ciBuildSpec = new CiLatestBuildOfBranch( branch );
                        }
                        else
                        {
                            ciBuildSpec = null;
                        }

                        return true;
                    }

                    switch ( kind )
                    {
                        case DependencySourceKind.Feed:
                            {
                                var version = item.Element( "Version" )?.Value;

                                // Note that the version can be null here. It means that the version should default to the version defined in Versions.props.

                                // A Default origin means the dependency was never configured with the 'dependencies set' command, so the source code
                                // is its only authoritative source -- and we have just loaded that value into file._dependencies. Restoring the version
                                // stored in this generated file instead would make the file its own input: the value written by an earlier run would be
                                // read back and written again indefinitely, so bumping the version in source code, or with 'dependencies update-eng',
                                // would have no effect until the file is deleted.
                                if ( origin == DependencyConfigurationOrigin.Default
                                     && file._dependencies.TryGetValue( name, out var defaultSource )
                                     && defaultSource.SourceKind == DependencySourceKind.Feed )
                                {
                                    if ( version != null && version != defaultSource.Version )
                                    {
                                        console.WriteMessage(
                                            $"The version {version} of '{name}' stored in '{filePath}' is obsolete. Using the default version {defaultSource.Version}." );
                                    }

                                    break;
                                }

                                file._dependencies[name] = DependencySource.CreateFeed( version, origin );

                                break;
                            }

                        case DependencySourceKind.Local:
                            {
                                var localPath = item.Element( "Path" )?.Value;
                                var dependencySource = DependencySource.CreateLocalDependency( origin, localPath );

                                if ( product.TryGetDependency( name, out var parametrizedDependency ) && parametrizedDependency.Alias != null )
                                {
                                    // Aliased Local: import the transformed copy under dependencies/{Key}/, written at fetch time.
                                    dependencySource.VersionFile = Path.Combine(
                                        TeamCityHelper.GetRestoredDependencyDirectory( context.RepoDirectory, parametrizedDependency.Key ),
                                        parametrizedDependency.Key + ".Import.props" );
                                }
                                else
                                {
                                    var producerName = parametrizedDependency?.Definition.Name ?? name;

                                    dependencySource.VersionFile = Path.Combine(
                                        dependencySource.GetResolvedLocalPath( context, producerName ),
                                        producerName + ".Import.props" );
                                }

                                file._dependencies[name] = dependencySource;

                                break;
                            }

                        case DependencySourceKind.RestoredDependency:
                            {
                                if ( !TryGetBuildId( out var versionFile, out var buildSpec ) )
                                {
                                    return false;
                                }

                                if ( context.IsContinuousIntegrationBuild )
                                {
                                    if ( buildSpec == null )
                                    {
                                        throw new InvalidOperationException( "CiBuildId cannot be null when running under TeamCity." );
                                    }

                                    var dependencySource = DependencySource.CreateRestoredDependency( (CiBuildId) buildSpec, origin );

                                    dependencySource.VersionFile = TeamCityHelper.GetRestoredDependencyVersionFile( context.RepoDirectory, name );

                                    file._dependencies[name] = dependencySource;
                                }
                                else
                                {
                                    DependencySource dependencySource;

                                    if ( buildSpec != null )
                                    {
                                        // We can have a restored dependency on a developer machine because of transitive dependencies
                                        // of TeamCity build. In this case, we consider that the source is the CI build itself
                                        // -- the exact build number with which the first-level dependency was built.

                                        dependencySource = DependencySource.CreateBuildServerSource( buildSpec, origin );
                                    }
                                    else
                                    {
                                        // On Docker, the local dependencies of the host are copied as restored dependencies in the container.

                                        dependencySource = DependencySource.CreateRestoredDependency( null, origin );
                                    }

                                    dependencySource.VersionFile = versionFile;
                                    file._dependencies[name] = dependencySource;
                                }

                                break;
                            }

                        case DependencySourceKind.BuildServer:
                            {
                                if ( !TryGetBuildId( out var versionFile, out var buildSpec ) )
                                {
                                    return false;
                                }

                                if ( buildSpec == null )
                                {
                                    throw new InvalidOperationException( "CiBuildId cannot be null when the source kind is BuildServer." );
                                }

                                var dependencySource =
                                    DependencySource.CreateBuildServerSource(
                                        buildSpec,
                                        origin );

                                dependencySource.VersionFile = versionFile;
                                file._dependencies[name] = dependencySource;

                                break;
                            }

                        default:
                            throw new InvalidVersionFileException();
                    }
                }
            }

            return true;
        }

        public bool TryWrite( BuildContext context, bool wsl = false )
        {
            var console = context.Console;
            var product = context.Product;

            // Local function to convert Windows paths to WSL format when needed
            string TransformPath( string path )
            {
                if ( !wsl )
                {
                    return path;
                }

                // Convert Windows path to WSL: C:\path -> /mnt/c/path
                if ( path is [_, ':', _, ..] && (path[2] == '\\' || path[2] == '/') )
                {
                    var drive = char.ToLower( path[0], CultureInfo.InvariantCulture );
                    var remainder = path.Substring( 2 ).Replace( "\\", "/", StringComparison.Ordinal );

                    return $"/mnt/{drive}{remainder}";
                }

                return path;
            }

            // Use WslFilePath property when wsl=true
            var filePath = wsl ? this.WslFilePath : this.FilePath;

            console.WriteMessage( $"Writing '{filePath}'." );

            StreamWriter? dockerMountsWriter;

            if ( context.Product.UseDocker && !wsl )
            {
                var dockersMountsPath = Path.Combine( Path.GetDirectoryName( this.FilePath )!, "DockerMounts.g.ps1" );
                console.WriteMessage( $"Writing '{dockersMountsPath}'." );
                dockerMountsWriter = File.CreateText( dockersMountsPath );

                dockerMountsWriter.WriteLine(
                    $"# File generated by PostSharp.Engineering {VersionHelper.EngineeringVersion}, method {nameof(DependenciesConfigurationFile)}.{nameof(this.TryWrite)}." );

                dockerMountsWriter.WriteLine();
            }
            else
            {
                dockerMountsWriter = null;
            }

            var project = new XElement( "Project", new XAttribute( "InitialTargets", "VerifyProductDependencies" ) );
            var document = new XDocument( project );

            project.Add(
                new XComment(
                    $"File generated by PostSharp.Engineering {VersionHelper.EngineeringVersion}, method {nameof(DependenciesConfigurationFile)}.{nameof(this.TryWrite)}." ) );

            var requiredFiles = new List<string>();

            void AddImport( string file, bool required = true, string? label = null, bool addDockerMountPoint = true )
            {
                // We used to generate relative paths and not absolute because the filesystem could be accessed from a different machine or virtual
                // machine. Now, we are using absolute path because we want to support junctions in source dependencies. It seems that both
                // requirements cannot be reconciled.

                // Transform file path for WSL if needed (for XML content)
                var transformedFile = TransformPath( file );

                var element = new XElement(
                    "Import",
                    new XAttribute( "Project", transformedFile ),
                    new XAttribute( "Condition", $"Exists( '{transformedFile}' )" ) );

                if ( label != null )
                {
                    element.Add( new XAttribute( "Label", label ) );
                }

                project.Add( element );

                if ( required )
                {
                    requiredFiles.Add( transformedFile );
                }

                if ( dockerMountsWriter != null && addDockerMountPoint )
                {
                    // Docker mount points use the original Windows path (not transformed)
                    var mountPoint = Path.GetDirectoryName( file )!;
                    dockerMountsWriter.WriteLine( $"# {file}" );
                    dockerMountsWriter.WriteLine( $"$VolumeMappings += \"{mountPoint}:{mountPoint}:ro\"" );
                    dockerMountsWriter.WriteLine( $"$MountPoints += \"{mountPoint}\"" );
                    dockerMountsWriter.WriteLine();
                }
            }

            if ( this.LocalBuildFile != null )
            {
                AddImport( this.LocalBuildFile, false, "Current", false );
            }

            var itemGroup = new XElement( "ItemGroup" );
            project.Add( itemGroup );

            var propertyGroup = new XElement( "PropertyGroup" );
            project.Add( propertyGroup );

            foreach ( var dependency in this.Dependencies.OrderBy( d => d.Key ) )
            {
                var ignoreDependency = false;

                var dependencySource = dependency.Value;
                var dependencyDefinition = product.GetDependencyDefinition( dependency.Key );

                var keyWithoutDot = product.TryGetDependency( dependency.Key, out var parametrizedDependency )
                    ? parametrizedDependency.KeyWithoutDot
                    : dependencyDefinition.NameWithoutDot;

                var item = new XElement(
                    "LocalDependencySource",
                    new XAttribute( "Include", dependency.Key ),
                    new XElement( "Kind", dependencySource.SourceKind ) );

                void AddMetadataToItemIfNotNull( string name, string? value )
                {
                    if ( value != null )
                    {
                        item.Add( new XElement( name, value ) );
                    }
                }

                void WriteBuildServerSource()
                {
                    switch ( dependencySource.BuildServerSource )
                    {
                        case CiLatestBuildOfBranch branch:
                            AddMetadataToItemIfNotNull( "Branch", branch.Name );

                            break;

                        case CiBuildId buildId:
                            AddMetadataToItemIfNotNull( "BuildNumber", buildId.BuildNumber.ToString( CultureInfo.InvariantCulture ) );
                            AddMetadataToItemIfNotNull( "CiBuildTypeId", buildId.BuildTypeId );

                            break;
                    }
                }

                switch ( dependencySource.SourceKind )
                {
                    case DependencySourceKind.BuildServer:
                    case DependencySourceKind.RestoredDependency when !context.IsContinuousIntegrationBuild:
                        {
                            var versionFile = dependencySource.VersionFile;

                            if ( versionFile == null )
                            {
                                throw new InvalidOperationException(
                                    $"'{this.FilePath}': The VersionFile property of dependency '{dependency.Key}' is not set." );
                            }

                            WriteBuildServerSource();

                            AddMetadataToItemIfNotNull( "VersionFile", TransformPath( versionFile ) );
                            AddImport( versionFile );
                        }

                        break;

                    case DependencySourceKind.Local:
                        {
                            if ( dependencySource.LocalPath != null )
                            {
                                AddMetadataToItemIfNotNull( "Path", TransformPath( dependencySource.LocalPath ) );
                            }

                            string importProjectFile;

                            if ( parametrizedDependency?.Alias != null )
                            {
                                // Aliased Local: import the transformed copy under dependencies/{Key}/, written by Phase 7's transform.
                                importProjectFile = Path.GetFullPath(
                                    Path.Combine(
                                        TeamCityHelper.GetRestoredDependencyDirectory( context.RepoDirectory, parametrizedDependency.Key ),
                                        parametrizedDependency.Key + ".Import.props" ) );
                            }
                            else
                            {
                                importProjectFile = Path.GetFullPath(
                                    Path.Combine(
                                        dependencySource.GetResolvedLocalPath( context, dependencyDefinition.Name ),
                                        dependencyDefinition.Name + ".Import.props" ) );
                            }

                            AddImport( importProjectFile );
                        }

                        break;

                    case DependencySourceKind.RestoredDependency:
                        {
                            var importProjectFile = TeamCityHelper.GetRestoredDependencyVersionFile( context.RepoDirectory, dependency.Key );

                            AddImport( importProjectFile );

                            WriteBuildServerSource();
                        }

                        break;

                    case DependencySourceKind.Feed:
                        {
                            AddMetadataToItemIfNotNull( "Version", dependencySource.Version );

                            // We must also save a property with the version, and set it before the imports, otherwise
                            // the imports will override the setting in case of shared transitive dependency.
                            // Only add the version property if we have an actual version. An empty version property
                            // would incorrectly override a version set elsewhere.

                            if ( !string.IsNullOrEmpty( dependencySource.Version ) )
                            {
                                propertyGroup.Add( new XElement( $"{keyWithoutDot}Version", dependencySource.Version ) );
                            }
                        }

                        break;

                    default:
                        throw new InvalidVersionFileException();
                }

                item.Add( new XElement( "Origin", dependencySource.Origin ) );

                if ( !ignoreDependency )
                {
                    itemGroup.Add( item );
                }
            }

            propertyGroup.Add( new XElement( "ProductFamily", context.Product.ProductFamily.Name ) );
            propertyGroup.Add( new XElement( "ProductFamilyVersion", context.Product.ProductFamily.Version ) );
            propertyGroup.Add( new XElement( "BuildDate", $"$({context.Product.ProductNameWithoutDot}BuildDate)" ) );

            // The following properties are NOT related to dependencies. They are put here (instead of in a separate file) for convenience.
            propertyGroup.Add( new XElement( "PostSharpEngineeringExePath", TransformPath( context.Product.BuildExePath ) ) );
            propertyGroup.Add( new XElement( "PostSharpEngineeringDataDirectory", TransformPath( PathHelper.GetEngineeringDataDirectory() ) ) );

            if ( product.MSBuildVersion != null )
            {
                var msbuild = MSBuildHelper.FindMSBuildExe( context );

                if ( msbuild != null )
                {
                    propertyGroup.Add( new XElement( "MSBuildExePath", "\"" + TransformPath( msbuild ) + "\"" ) );
                }
            }

            var verifyFilesTarget = new XElement(
                "Target",
                new XAttribute( "Name", "VerifyProductDependencies" ),
                new XAttribute( "Condition", "!$(MSBuildProjectName.StartsWith('Build'))" ) );

            project.Add( verifyFilesTarget );

            foreach ( var requiredFile in requiredFiles )
            {
                verifyFilesTarget.Add(
                    new XElement(
                        "Error",
                        new XAttribute( "Text", $"The dependency '{requiredFile}' is missing." ),
                        new XAttribute( "Condition", $"!Exists( '{requiredFile}' )" ) ) );
            }

            document.Save( filePath );
            dockerMountsWriter?.Dispose();

            return true;
        }

        public void Print( BuildContext context )
        {
            var table = new Table();

            table.AddColumn( "Id" );
            table.AddColumn( "Name" );
            table.AddColumn( "Source" );
            table.AddColumn( "Path" );

            // Add direct dependencies.
            for ( var i = 0; i < context.Product.ParametrizedDependencies.Length; i++ )
            {
                var key = context.Product.ParametrizedDependencies[i].Key;

                var rowNumber = (i + 1).ToString( CultureInfo.InvariantCulture );

                if ( !this.Dependencies.TryGetValue( key, out var source ) )
                {
                    table.AddRow( rowNumber, key, "<missing>", "" );
                }
                else
                {
                    table.AddRow( rowNumber, key, source.ToString(), source.VersionFile ?? "" );
                }
            }

            // Add implicit dependencies (if previously fetched).
            foreach ( var dependency in this.Dependencies )
            {
                if ( context.Product.ParametrizedDependencies.Any( d => d.Key == dependency.Key ) )
                {
                    continue;
                }

                table.AddRow( "*", dependency.Key, dependency.Value.ToString(), dependency.Value.VersionFile ?? "" );
            }

            context.Console.Write( table );
        }

        public bool Fetch( BuildContext context )
        {
            // If we have any non-feed dependency that does not have a resolved VersionFile, it means that we have not fetched yet. 
            if ( this.Dependencies.Any( d => d.Value.SourceKind != DependencySourceKind.Feed && d.Value.VersionFile == null ) )
            {
                context.Console.WriteMessage( $"Fetching dependencies for configuration {this.Configuration}." );

                if ( !DependenciesHelper.UpdateOrFetchDependencies( context, this.Configuration, this, false ) )
                {
                    return false;
                }
            }

            return true;
        }

        internal static string GetPath( BuildContext context, CommonCommandSettings settings, BuildConfiguration configuration )
            => Path.Combine(
                context.RepoDirectory,
                context.Product.EngineeringDirectory,
                $"Versions.{configuration}.{(context.IsContinuousIntegrationBuild ? "ci." : "")}g.props" );

        internal static string GetWslPath( BuildContext context, CommonCommandSettings settings, BuildConfiguration configuration )
            => GetPath( context, settings, configuration ).Replace( ".g.props", ".wsl.g.props", StringComparison.Ordinal );
    }
}