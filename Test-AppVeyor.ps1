#
# Copyright (c) 2026 ETH Zürich, IT Services
#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at http://mozilla.org/MPL/2.0/.
#

# Prerequisite: Install-Module powershell-yaml -Scope CurrentUser
#Requires -Modules powershell-yaml

param([string] $Configuration = (Join-Path $PSScriptRoot 'appveyor-test.yml'))

$ErrorActionPreference = 'Stop'
$build = ConvertFrom-Yaml (Get-Content -LiteralPath $Configuration -Raw)
$found = $false

foreach ($step in $build.test_script)
{
	$command = if ($step -is [string]) { $step } else { $step.cmd }

	if ([string]::IsNullOrWhiteSpace($command))
	{
		continue
	}

	# Keep quoted values such as -targetargs:"..." together as one argument.
	$arguments = @([regex]::Matches($command, '(?:[^\s"]|"[^"]*")+').Value -replace '"', '')

	if ($arguments[0] -match '(^|[\\/])OpenCover\.Console\.exe$' -and $arguments -match '^-target:(.*[\\/])?vstest\.console\.exe$')
	{
		$found = $true

		if ($arguments -notcontains '-returntargetcode')
		{
			throw "OpenCover must propagate the VSTest exit code. Missing -returntargetcode in $Configuration for $command"
		}
	}
}

if (!$found)
{
	throw "No OpenCover test commands found in $Configuration."
}
