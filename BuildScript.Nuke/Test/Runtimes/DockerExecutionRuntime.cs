// Copyright (c) rubicon IT GmbH, www.rubicon.eu
// 
// See the NOTICE file distributed with this work for additional information
// regarding copyright ownership.  rubicon licenses this file to you under
// the Apache License, Version 2.0 (the "License"); you may not use this
// file except in compliance with the License.  You may obtain a copy of the
// License at
// 
//   http://www.apache.org/licenses/LICENSE-2.0
// 
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
// WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.  See the
// License for the specific language governing permissions and limitations
// under the License.

using System;
using System.Linq;
using Nuke.Common;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.Docker;
using Remotion.BuildScript.Test.Dimensions;
using Remotion.BuildScript.Util;

namespace Remotion.BuildScript.Test.Runtimes;

public class DockerExecutionRuntime : ITestExecutionRuntime
{
  private readonly string _image;
  private readonly string _isolationMode;
  private readonly IDockerRunSettingsCustomizer _dockerRunSettingsCustomizer;

  public DockerExecutionRuntime (string image, string isolationMode, IDockerRunSettingsCustomizer dockerRunSettingsCustomizer)
  {
    _image = image;
    _isolationMode = isolationMode;
    _dockerRunSettingsCustomizer = dockerRunSettingsCustomizer;
  }

  public void ExecuteTests (TestExecutionContext context)
  {
    var solutionFolder = context.Build.Solution.Directory;

    var dockerRunSettings = new DockerRunSettings()
        .EnableProcessLogOutput()
        .SetImage(_image)
        .When(!string.IsNullOrEmpty(_isolationMode), s => s
            .SetIsolation(_isolationMode)
        )
        .EnableRm()
        .AddVolume($"{solutionFolder}:{solutionFolder}")
        .AddVolume($"{context.Build.LogFolder}:{context.Build.LogFolder}")
        .When(context.TestMatrixRow.GetDimension<TargetFrameworks>().IsNetFramework, s =>
        {
          var platform = context.TestMatrixRow.GetDimension<Platforms>();
          var dotnetPath = DotnetUtil.GetDotnetPath(platform);
          Assert.DirectoryExists(dotnetPath, $"The .NET SDK ({platform}) needs to be installed.");

          return s.AddVolume($"{dotnetPath}:{dotnetPath}");
        })
        .SetEntrypoint(context.DotNetTestSettings.ProcessToolPath)
        .SetArgs(context.DotNetTestSettings.GetProcessArguments().AsArguments().RenderAsArray())
        .SetProcessArgumentConfigurator(arguments =>
        {
          return OperatingSystem.IsWindows()
              ? arguments.InsertAt(1, "--quiet")
              : arguments;
        });

    // Forward environment variables from the DotNetTestSettings to docker as `--env ...` arguments
    var hostEnvironment = EnvironmentInfo.Variables.ToDictionary(
        e => e.Key,
        e => e.Value,
        StringComparer.OrdinalIgnoreCase);
    foreach (var (key, value) in context.DotNetTestSettings.ProcessEnvironmentVariables)
    {
      if (!hostEnvironment.TryGetValue(key, out var hostValue) || hostValue != value)
        dockerRunSettings = dockerRunSettings.AddEnv($"{key}={value}");
    }

    dockerRunSettings = _dockerRunSettingsCustomizer.CustomizeDockerRunSettings(context, dockerRunSettings);

    var process = ProcessTasks.StartProcess(dockerRunSettings);
    process.WaitForExit();

    context.ExitCode = process.ExitCode;
  }
}