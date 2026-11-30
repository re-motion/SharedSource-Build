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
using Nuke.Common.CI.TeamCity;
using Nuke.Common.IO;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.DotNet;
using Remotion.BuildScript.Test;
using Remotion.BuildScript.Util;
using Serilog;

namespace Remotion.BuildScript.TestPlan;

public class TestCase : ITestCase
{
  public string Name { get; }

  public ProjectMetadata Project { get; }

  public TestMatrixRow TestMatrixRow { get; }

  public TestConfiguration TestConfiguration { get; }

  public TestCase (ProjectMetadata project, TestMatrixRow testMatrixRow, TestConfiguration testConfiguration)
  {
    ArgumentNullException.ThrowIfNull(project);
    ArgumentNullException.ThrowIfNull(testMatrixRow);
    ArgumentNullException.ThrowIfNull(testConfiguration);

    Name = testMatrixRow.ToString();
    Project = project;
    TestMatrixRow = testMatrixRow;
    TestConfiguration = testConfiguration;
  }

  public void Execute (ITestContext testContext)
  {
    using var _ = GroupingBlock.Start($"Test row '{TestMatrixRow}' for project '{Project.Name}'");

    var resultFilePath = CreateResultFilePath(testContext);

    var dotNetTestSettings = CreateDotNetTestSettings(testContext);

    var testExecutionContext = new TestExecutionContext(
        testContext.Build,
        Project,
        testContext.TestParameters,
        testContext.TestResources,
        TestMatrixRow,
        dotNetTestSettings);
    var testExecutionRuntime = TestConfiguration.TestExecutionRuntimeFactory.CreateTestExecutionRuntime(testExecutionContext);

    Action<TestExecutionContext> next = context => testExecutionRuntime.ExecuteTests(context);
    foreach (var testExecutionWrapper in TestConfiguration.TestExecutionWrappers.Reverse())
    {
      var myNext = next;
      next = context => testExecutionWrapper.ExecuteTests(context, myNext);
    }

    next(testExecutionContext);

    // For unexpected exit code we want the build to fail after all tests are executed to ensure that the error is inspected
    var exitCode = testExecutionContext.ExitCode;
    if (exitCode != 0 && exitCode != 1)
    {
      Log.Fatal($"Test execution for '{Project.Name}' with '{TestMatrixRow}' failed with exit code {exitCode}.");
      testContext.FatalFailure = true;
      return;
    }

    if (resultFilePath.FileExists())
    {
      var passedTests = int.Parse(XmlTasks.XmlPeekSingle(resultFilePath, "//@passed")!);
      var failedTests = int.Parse(XmlTasks.XmlPeekSingle(resultFilePath, "//@failed")!);
      var totalTests = int.Parse(XmlTasks.XmlPeekSingle(resultFilePath, "//@total")!);

      if (exitCode == 0)
      {
        Log.Information($"Test execution for '{Project.Name}' with '{TestMatrixRow}' succeeded. ({totalTests} tests)");
      }
      else
      {
        Log.Error($"Test execution for '{Project.Name}' with '{TestMatrixRow}' failed. ({failedTests}/{totalTests} failed tests)");
      }

      TeamCity.Instance?.ImportData(TeamCityImportType.mstest, resultFilePath, verbose: true, action: TeamCityNoDataPublishedAction.error);

      testContext.PassedTestCount += passedTests;
      testContext.FailedTestCount += failedTests;
      testContext.TotalTestCount += totalTests;
    }
    else
    {
      if (exitCode == 0)
      {
        Log.Warning(
            $"Test execution for '{Project.Name}' with '{TestMatrixRow}' did not produce an output file but reported exit code = 0. "
            + "This can be correct if the target framework is not supported or if there are no tests to execute.");
      }
      else
      {
        Log.Error($"Test execution for '{Project.Name}' with '{TestMatrixRow}' did not produce any outputs.");
      }
    }
  }

  protected virtual DotNetTestSettings CreateDotNetTestSettings (ITestContext testContext)
  {
    var resultFilePath = CreateResultFilePath(testContext);

    var dotNetTestSettings = new DotNetTestSettings()
        .SetProjectFile(Project.FilePath)
        .AddLoggers($"trx;LogFileName={resultFilePath}")
        .EnableNoRestore()
        .EnableNoBuild()
        .When(!string.IsNullOrEmpty(testContext.Build.TestFilter), s => s
            .SetFilter(testContext.Build.TestFilter)
        )
        // Disable workload update notifications to prevent race condition when using an older SDK version (see RMSRCBUILD-335)
        .SetProcessEnvironmentVariable("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "true");

    foreach (var configure in TestMatrixRow.Elements.OfType<IConfigureTestSettings>())
      dotNetTestSettings = configure.ConfigureTestSettings(dotNetTestSettings);

    return dotNetTestSettings;
  }

  protected AbsolutePath CreateResultFilePath (ITestContext testContext)
  {
    var assemblyName = Project.GetMetadata(RemotionBuildMetadataProperties.AssemblyName);
    var resultFileName = $"{assemblyName}.{string.Join(".", TestMatrixRow.Elements)}.xml";
    return testContext.Build.LogFolder / resultFileName;
  }
}