#
# Copyright (c) 2026 ETH Zürich, IT Services
#
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at http://mozilla.org/MPL/2.0/.
#

$ErrorActionPreference = 'Stop'
$validator = Join-Path $PSScriptRoot 'Test-AppVeyor.ps1'
$fixture = [System.IO.Path]::GetTempFileName()

function Assert-Configuration($yaml, $expectedError)
{
	Set-Content -LiteralPath $fixture -Value $yaml -Encoding UTF8

	try
	{
		& $validator -Configuration $fixture
	}
	catch
	{
		if ($expectedError -and $_.Exception.Message.StartsWith($expectedError))
		{
			return
		}

		throw
	}

	if ($expectedError)
	{
		throw "Expected '$expectedError' for $yaml"
	}
}

try
{
	& $validator

	$missing = 'OpenCover must propagate the VSTest exit code'
	$command = '.\tools\OpenCover.Console.exe -target:"vstest.console.exe"'
	$valid = "$command -returntargetcode"

	# A valid first command would mask a skipped second command in the old line-based check.
	$folded = @"
test_script:
  - $valid
  - >-
    .\tools\OpenCover.Console.exe
    -target:"vstest.console.exe"
"@

	Assert-Configuration "$folded -returntargetcode"
	Assert-Configuration $folded $missing
	Assert-Configuration @"
test_script:
  - cmd: >-
      $command
      -returntargetcode
"@
	Assert-Configuration "test_script: [ '$command' ]" $missing
	Assert-Configuration "test_script: [ '$valid' ]"
	Assert-Configuration "test_script: []" 'No OpenCover test commands found'
	Assert-Configuration @"
test_script:
  - $valid
  - $command # -returntargetcode
"@ $missing
	Assert-Configuration @"
test_script:
  - $command -targetargs:"tests.dll -returntargetcode /InIsolation"
"@ $missing
}
finally
{
	Remove-Item -LiteralPath $fixture
}
