#
# Copyright (c) 2026 ETH Zürich, IT Services
#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at http://mozilla.org/MPL/2.0/.
#

$ErrorActionPreference = 'Stop'

$configuration = Join-Path $PSScriptRoot 'appveyor-test.yml'
$commands = @(Select-String -LiteralPath $configuration -Pattern '^\s*-\s+.*OpenCover\.Console\.exe\s+.*vstest\.console\.exe')

if ($commands.Count -eq 0)
{
	throw 'No OpenCover test commands found in the AppVeyor configuration.'
}

foreach ($command in $commands)
{
	if ($command.Line -notmatch '\s-returntargetcode(\s|$)')
	{
		throw "OpenCover must propagate the VSTest exit code on line $($command.LineNumber) of $configuration."
	}
}
