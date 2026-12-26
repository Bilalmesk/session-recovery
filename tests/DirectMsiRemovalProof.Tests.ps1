BeforeAll {
    $verdict = Join-Path $PSScriptRoot 'Get-DirectMsiRemovalVerdict.ps1'
    $absent = 'status=absent'
    $empty = 'status=complete knownNames=0 otherEntries=0'
    $notRecorded = 'msiTargetRemove2327=not-recorded'
    $shared = 'msiTargetRemove2327=32'
}

Describe 'Direct-MSI controlled diagnostic verdicts' {
    It 'requires clean actual removal for independent A and B' {
        (& $verdict A 0 $absent $notRecorded $true $false $false) | Should -BeExactly 'clean-removal'
        (& $verdict B 0 $absent $notRecorded $true $true $false) | Should -BeExactly 'clean-removal'
        # The bounded grace period can clear a transient violation. Retain the log code as evidence.
        (& $verdict B 0 $absent $shared $true $true $false) | Should -BeExactly 'clean-removal'
    }
    It 'rejects residual directories even if empty and code 32 is recorded' {
        (& $verdict A 0 $empty $shared $true $false $false) | Should -BeExactly 'inconclusive'
        (& $verdict B 0 $empty $shared $true $true $false) | Should -BeExactly 'inconclusive'
    }
    It 'recognizes only the intended held-handle empty-residue negative control' {
        (& $verdict C 0 $empty $shared $true $false $true) | Should -BeExactly 'expected-sharing-violation'
        (& $verdict C 0 $absent $shared $true $false $true) | Should -BeExactly 'inconclusive'
        (& $verdict C 0 $empty $notRecorded $true $false $true) | Should -BeExactly 'inconclusive'
        (& $verdict C 0 $empty 'msiTargetRemove2327=5,32' $true $false $true) | Should -BeExactly 'inconclusive'
        (& $verdict C 0 'status=complete knownNames=1 otherEntries=0' $shared $true $false $true) | Should -BeExactly 'inconclusive'
        (& $verdict C 0 $empty $shared $true $false $false) | Should -BeExactly 'inconclusive'
        (& $verdict C 0 $empty $shared $true $true $true) | Should -BeExactly 'inconclusive'
        (& $verdict C 1603 $empty $shared $true $false $true) | Should -BeExactly 'inconclusive'
    }
    It 'cannot pass when the sentinel, renderer evidence, or bounded log observation is missing' {
        (& $verdict A 0 $absent $notRecorded $false $false $false) | Should -BeExactly 'inconclusive'
        (& $verdict B 0 $absent $notRecorded $true $false $false) | Should -BeExactly 'inconclusive'
        (& $verdict A 0 $absent $notRecorded $true $true $false) | Should -BeExactly 'inconclusive'
        (& $verdict A 0 $absent $notRecorded $true $false $true) | Should -BeExactly 'inconclusive'
        (& $verdict C 0 $empty $shared $false $false $true) | Should -BeExactly 'inconclusive'
        (& $verdict A 0 $absent 'msiTargetRemove2327=unavailable' $true $false $false) | Should -BeExactly 'inconclusive'
        (& $verdict A 0 $absent 'msiTargetRemove2327=oversize' $true $false $false) | Should -BeExactly 'inconclusive'
        (& $verdict A 0 $absent $notRecorded $true $false $false) | Should -Not -BeExactly 'expected-sharing-violation'
        (& $verdict A 1605 $absent $notRecorded $true $false $false) | Should -BeExactly 'inconclusive'
        (& $verdict c 0 $absent $notRecorded $true $false $false) | Should -BeExactly 'inconclusive'
    }
}
