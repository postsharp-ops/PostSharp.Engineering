// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

using JetBrains.Annotations;
using PostSharp.Engineering.BuildTools.Build.Files;
using PostSharp.Engineering.BuildTools.Build.Publishing;
using Spectre.Console.Cli;
using System;
using System.ComponentModel;
using System.Text;

#pragma warning disable CA1305

namespace PostSharp.Engineering.BuildTools.Build;

/// <summary>
/// Base for <see cref="BuildSettings"/> and <see cref="PublishSettings"/>. Defines a <see cref="BuildConfiguration"/>
/// option that resolves to the configuration of the latest build if any was define, otherwise to Debug.
/// </summary>
[PublicAPI]
public class BaseBuildSettings : CommonCommandSettings
{
    private BuildConfiguration? _resolvedConfiguration;
    private BuildConfiguration? _specifiedConfiguration;

    [Description( "Sets the build configuration (Debug | Release | Public)" )]
    [CommandOption( "-c|--configuration" )]
    public BuildConfiguration BuildConfiguration
    {
        get
            => this._resolvedConfiguration
               ?? throw new InvalidOperationException( "Call the Initialize method or set the BuildConfiguration first ." );
        set => this._specifiedConfiguration = value;
    }

    [Description( "Overrides the .NET SDK version." )]
    [CommandOption( "--sdk-version" )]
    public string? SdkVersion { get; init; }

    protected override void AppendSettings( StringBuilder stringBuilder )
    {
        base.AppendSettings( stringBuilder );

        this.AppendConfiguration( stringBuilder );

        if ( !string.IsNullOrEmpty( this.SdkVersion ) )
        {
            stringBuilder.Append( $"--sdk-version {this.SdkVersion} " );
        }
    }

    /// <summary>
    /// Appends the <c>-c</c> option with the resolved <see cref="BuildConfiguration"/>, if it has been resolved.
    /// </summary>
    protected void AppendConfiguration( StringBuilder stringBuilder )
    {
        if ( this._resolvedConfiguration != null )
        {
            stringBuilder.Append( $"-c {this._resolvedConfiguration} " );
        }
    }

    public override void Initialize( BuildContext context )
    {
        if ( this._specifiedConfiguration != null )
        {
            this._resolvedConfiguration = this._specifiedConfiguration;

            return;
        }

        var defaultConfiguration = ConfigurationNeutralVersionFile.ReadDefaultConfiguration( context );

        if ( defaultConfiguration == null )
        {
            context.Console.WriteMessage( $"Using the default configuration Debug." );

            this._resolvedConfiguration = BuildConfiguration.Debug;
        }
        else
        {
            context.Console.WriteMessage( $"Using the prepared build configuration: {defaultConfiguration.Value}." );

            this._resolvedConfiguration = defaultConfiguration.Value;
        }
    }

    public void OverrideDefaultBuildConfiguration( BuildConfiguration configuration )
    {
        if ( this._specifiedConfiguration == null )
        {
            this._resolvedConfiguration = configuration;
        }
    }
}