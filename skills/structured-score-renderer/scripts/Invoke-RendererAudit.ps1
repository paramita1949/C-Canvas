[CmdletBinding()]
param(
    [ValidateSet('Fixtures','Corpus','All')][string]$Mode='All',
    [string]$CorpusPath='D:/歌曲/码谱/1218诗歌',
    [string]$AssemblyPath,
    [Parameter(Mandatory)][string]$OutputRoot,
    [switch]$RenderCorpus,
    [switch]$InkAudit,
    [ValidateRange(0,100000)][int]$MaxFiles=0
)
$ErrorActionPreference='Stop'
$repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$bin=Join-Path $repository 'bin/Debug/net8.0-windows/win-x64'
if(!$AssemblyPath){$AssemblyPath=Join-Path $bin 'CanvasCast.dll'}
$AssemblyPath=[IO.Path]::GetFullPath($AssemblyPath)
$OutputRoot=[IO.Path]::GetFullPath($OutputRoot)
if($OutputRoot.Equals($repository,[StringComparison]::OrdinalIgnoreCase) -or
   $OutputRoot.StartsWith($repository+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){
    throw '审计结果必须放仓库外，不创建源码副本或测试工程。'
}
$output=Join-Path $OutputRoot ('audit-'+[Guid]::NewGuid().ToString('N').Substring(0,12))
New-Item -ItemType Directory -Path $output -Force|Out-Null
$env:PATH="$bin;$env:PATH"
[Reflection.Assembly]::LoadFrom((Join-Path $bin 'SkiaSharp.dll'))|Out-Null
$assembly=[Reflection.Assembly]::LoadFrom($AssemblyPath)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$renderer=$assembly.GetType('ImageColorChanger.Services.OnlineScores.ExtendedScoreNotationRenderer')
$parse=$renderer.GetMethod('Parse',$flags)
$ct=[Threading.CancellationToken]::None
$style=[ImageColorChanger.Services.OnlineScores.StructuredScoreRenderStyle]::CreatePreset('adaptive-4x3-v1')
$fixtureResults=[Collections.Generic.List[object]]::new()
$corpusResults=[Collections.Generic.List[object]]::new()
$failures=[Collections.Generic.List[object]]::new()
$warnings=[Collections.Generic.List[object]]::new()
$inkPages=[Collections.Generic.List[object]]::new()
$inkType=$assembly.GetType('ImageColorChanger.Services.OnlineScores.StructuredScoreInkAuditor')
if($InkAudit){"INK_AUDIT_AVAILABLE=$($null -ne $inkType)"}
$watch=[Diagnostics.Stopwatch]::StartNew()

function Assert-CandidateCertificate($plan){
    $property=$plan.GetType().GetProperty('Candidates')
    if(!$property){return $false}
    $table=$plan.Candidates
    if(!$table.Count -or $table.Count -gt $plan.CandidatesMeasured){throw '候选质量表缺失或计数矛盾。'}
    if(@($table|Where-Object{$_.PageCount -lt $plan.PageCount -or
        $_.PageCount -eq $plan.PageCount -and $_.SemanticBreaks -lt $plan.SemanticBreaks}).Count){
        throw '所选计划被同页数更少语义拆分或更少页数的合法候选支配。'
    }
    foreach($candidate in $table){if(![double]::IsFinite($candidate.Badness) -or $candidate.SemanticBreaks -lt 0){throw '候选质量数值无效。'}}
    return $true
}

function New-Plan([string]$source){
    [ImageColorChanger.Services.OnlineScores.AdaptiveScoreLayoutPlanner]::CreatePlan($source,
        [ImageColorChanger.Services.OnlineScores.StructuredScoreLayout]::Paginated,$ct,$false,$style)
}

if($Mode -in @('Fixtures','All')){
    # Interior placement is important: a tail-only regression would miss the global scoring defect.
    foreach($prefix in 1..12){foreach($suffix in 1..8){foreach($kind in @('tie','tuplet')){
        $name="$kind-$prefix-$suffix"
        try{
            $middle=if($kind -eq 'tie'){'(5---|5)---|'}else{'(y3:5---|6---|7)---|'}
            $words=if($kind -eq 'tie'){'爱/'}else{'爱恩在'}
            $source="T:结构组合`n1=C4/4`nQ:"+('1234|'*$prefix)+$middle+('4321|'*$suffix)+
                "`nC:"+('主恩常在'*$prefix)+$words+('喜乐平安'*$suffix)+"`n"
            $original=$source
            $parsed=$parse.Invoke($null,@($source,$ct))
            $notes=$parsed.Sections[0].Blocks[0].Voices[0].Notes.ToArray()
            $arc=$parsed.Arcs[0]
            $start=[Array]::IndexOf($notes,$arc.Start);$end=[Array]::IndexOf($notes,$arc.End)
            $music=@($notes|ForEach-Object{"$($_.Symbol)|$($_.Octave)|$($_.Accidental)|$($_.Duration.N)/$($_.Duration.D)|$($_.LyricIndex)"}) -join ';'
            $plan=New-Plan $source
            $map=@($plan.SourceMaps[0]|Sort-Object SourceNote)
            if($map.Count -ne $notes.Count){throw '源音符映射丢失或重复。'}
            for($i=0;$i -lt $notes.Count;$i++){
                if($map[$i].SourceNote -ne $i -or $map[$i].SourceSystem -ne 0 -or $map[$i].Symbol -ne $notes[$i].Symbol){
                    throw '源身份/音符序列改变。'
                }
            }
            $cuts=[Math]::Max(0,$map[$end].DisplayRow-$map[$start].DisplayRow)
            if($source -ne $original){throw '合成源被修改。'}
            $again=$parse.Invoke($null,@($source,$ct)).Sections[0].Blocks[0].Voices[0]
            if((@($again.Notes|ForEach-Object{"$($_.Symbol)|$($_.Octave)|$($_.Accidental)|$($_.Duration.N)/$($_.Duration.D)|$($_.LyricIndex)"}) -join ';') -ne $music){
                throw '共享解析缓存被规划污染，音乐或歌词索引改变。'
            }
            $certificate=Assert-CandidateCertificate $plan
            # The exact reduction of a demonstrated valid same-pitch counterexample.
            if($kind -eq 'tie' -and $prefix -eq 12 -and $suffix -eq 4 -and $certificate -and $cuts -ne 0){
                throw '已确认的可避免内段延音拆分未修复。'
            }
            $fixtureResults.Add([pscustomobject]@{Name=$name;Kind=$kind;Prefix=$prefix;Suffix=$suffix;Source=$source;
                Pages=$plan.PageCount;Font=$plan.EffectiveFontSize;SemanticCuts=$cuts;Certificate=$certificate;
                Candidates=$plan.Candidates;SourceNoteIdentityPreserved=$true})
        }catch{$failures.Add([pscustomobject]@{Kind='fixture';Name=$name;Error=$_.Exception.Message})}
    }}}
    # Non-equivalent musical structures must not be classified as a tied sustain.
    $predicate=$renderer.GetMethod('IsAdaptiveSustainContinuation',$flags)
    $guards=@(
        @{Name='same-pitch-placeholder';Q='(1---|1)---|';C='主/';Expected=$true},
        @{Name='different-pitch';Q='(1---|2)---|';C='主/';Expected=$false},
        @{Name='new-lyric';Q='(1---|1)---|';C='主爱';Expected=$false},
        @{Name='different-octave';Q='(1---|1g)---|';C='主/';Expected=$false},
        @{Name='different-accidental';Q='(1#---|1)---|';C='主/';Expected=$false},
        @{Name='tuplet-not-tie';Q='(y1---|1)---|';C='主/';Expected=$false},
        @{Name='multiple-pitches';Q='(1---|1)2--|';C='主//';Expected=$false},
        @{Name='rest';Q='(1---|1)0--|';C='主//';Expected=$false}
    )
    foreach($guard in $guards){
        try{
            $source="T:边界保护`n1=C4/4`nQ:$($guard.Q)`nC:$($guard.C)"
            $parsed=$parse.Invoke($null,@($source,$ct));$voice=$parsed.Sections[0].Blocks[0].Voices[0]
            $measure=0;foreach($note in $voice.Notes){$note.Measure=$measure;if($note.Bar){$measure++}}
            $noteType=$voice.Notes[0].GetType()
            $tail=[Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($noteType))
            foreach($note in $voice.Notes){if($note.Measure -eq 1){$tail.Add($note)}}
            $voices=[Activator]::CreateInstance([Collections.Generic.Dictionary``2].MakeGenericType([int],$voice.GetType()))
            $voices.Add($voice.Id,$voice)
            $actual=$predicate.Invoke($null,@($tail,$parsed.Arcs,$voices))
            if($actual -ne $guard.Expected){throw "延音分类误判：$actual"}
            $fixtureResults.Add([pscustomobject]@{Name=$guard.Name;Kind='negative-guard';Pass=$true})
        }catch{$failures.Add([pscustomobject]@{Kind='guard';Name=$guard.Name;Error=$_.Exception.Message})}
    }
    foreach($spec in @(
        @{Name='overwide-tuplet-needs-split';Q='(y3:'+('1234|'*28)+'5)---|';C=('主恩常在'*28)+'爱';MustSplit=$true},
        @{Name='explicit-page-boundary';Source="Q:1234|`nC:主恩常在`n*`nQ:4321|`nC:喜乐平安";MinPages=2},
        @{Name='no-split-row-boundary';Source="Q!:1234|`nC:主恩常在`nQ:4321|`nC:喜乐平安"},
        @{Name='multi-verse-topology';Source="Q:1234|`nC1:主恩常在`nC2:喜乐平安`nQ:4321|`nC1:赞美救主`nC2:永远相伴"},
        @{Name='long-grouped-word';Source="Q:1234|5671|`nC:{慈爱永远长存}恩常在主赐平安"},
        @{Name='punctuation-and-low-dots';Source="Q:1d/2d/3d4d|5671|`nC:主，恩！常在（主）赐平安。"}
    )){
        try{
            $body=if($spec.ContainsKey('Source')){$spec.Source}else{"Q:$($spec.Q)`nC:$($spec.C)"}
            $source="T:范围保护`n1=C4/4`n"+$body
            $plan=New-Plan $source;$certificate=Assert-CandidateCertificate $plan
            if($spec.ContainsKey('MinPages') -and $plan.PageCount -lt $spec.MinPages){throw '显式分页被自动合并。'}
            if($spec.MustSplit -and $certificate -and $plan.SemanticBreaks -lt 1){throw '超宽组未报告必要语义拆分。'}
            $fixtureResults.Add([pscustomobject]@{Name=$spec.Name;Kind='scope-guard';Pass=$true;Pages=$plan.PageCount;SemanticCuts=$plan.SemanticBreaks;Certificate=$certificate})
        }catch{$failures.Add([pscustomobject]@{Kind='scope-guard';Name=$spec.Name;Error=$_.Exception.Message})}
    }
    "FIXTURES=$($fixtureResults.Count) PROTECTED_ARCS_CROSSING_ROWS=$(@($fixtureResults|Where-Object{$_.SemanticCuts -gt 0}).Count) CERTIFICATES=$(@($fixtureResults|Where-Object Certificate).Count)"
}

if($Mode -in @('Corpus','All')){
    if(!(Test-Path -LiteralPath $CorpusPath -PathType Container)){throw "语料目录不存在：$CorpusPath"}
    $files=@(Get-ChildItem -LiteralPath $CorpusPath -File -Filter '*.cscore'|Sort-Object FullName)
    if($MaxFiles -gt 0){$files=@($files|Select-Object -First $MaxFiles)}
    if(!$files.Count){throw '语料为空，不能报告整本通过。'}
    foreach($file in $files){
        try{
            $hash=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            $document=[ImageColorChanger.Services.OnlineScores.StructuredScoreDocument]::Read($file.FullName)
            $plan=New-Plan $document.Notation
            $certificate=Assert-CandidateCertificate $plan
            $diagnostics=@($renderer.GetMethod('GetDiagnostics').Invoke($null,@($document.Notation,$ct)))
            $corpusResults.Add([pscustomobject]@{File=$file.FullName;SHA256=$hash;Pages=$plan.PageCount;Font=$plan.EffectiveFontSize;
                SemanticBreaks=$plan.SemanticBreaks;Certificate=$certificate;Diagnostics=$diagnostics;Candidates=$plan.Candidates})
            if($diagnostics.Count){$warnings.Add([pscustomobject]@{Kind='source-diagnostic';File=$file.FullName;Details=$diagnostics})}
            if($plan.SemanticBreaks -gt 0){$warnings.Add([pscustomobject]@{Kind='semantic-split-review';File=$file.FullName;Count=$plan.SemanticBreaks})}
            if($RenderCorpus -or $InkAudit){
                # Inspect automatic smart geometry without altering saved manual/portable files.
                $draft=[ImageColorChanger.Services.OnlineScores.StructuredScoreDocument]::Read($file.FullName)
                $draft.OriginPath=$file.FullName
                $draft.GetType().GetProperty('RenderStyleOverride',$instance).SetValue($draft,$style.Clone())
                $draft.GetType().GetProperty('RenderChordsOverride',$instance).SetValue($draft,$false)
                $draft.Layout=[ImageColorChanger.Services.OnlineScores.StructuredScoreLayout]::Paginated
                $draft.CanvasEdits=$null;$draft.ManualPaginationProfiles=$null;$draft.PageLines=$null;$draft.PageLinesManual=$false
                $draft.CombinedPageLines=$null;$draft.CombinedPageLinesManual=$false
                $pages=$draft.CreateCanvas([SkiaSharp.SKColors]::Black,$ct)
                try{
                    if($InkAudit -and $inkType){foreach($page in $pages){
                        $ink=$inkType.GetMethod('Analyze').Invoke($null,@($page,$ct))
                        $inkPages.Add([pscustomobject]@{File=$file.FullName;Result=$ink})
                        if(!$ink.Complete){$failures.Add([pscustomobject]@{Kind='ink-audit-budget';File=$file.FullName;Page=$ink.Page;Limit=$ink.LimitReason})}
                        if($ink.Collisions.Count){$warnings.Add([pscustomobject]@{Kind='measured-ink-overlap-review';File=$file.FullName;Page=$ink.Page;Collisions=$ink.Collisions})}
                    }}
                    foreach($page in $pages){foreach($element in $page.Elements){
                        if($element.Kind -notin @('note','lyric')){continue}
                        $b=$element.Bounds($page.GetEdit($element.Id))
                        if($b.Left -lt -1 -or $b.Top -lt -1 -or $b.Right -gt $page.Width+1 -or $b.Bottom -gt $page.Height+1){
                            $failures.Add([pscustomobject]@{Kind='body-outside-page';File=$file.FullName;Page=$page.PageIndex+1;
                                Element=$element.Id;Label=$element.Label;Bounds=@($b.Left,$b.Top,$b.Right,$b.Bottom);Canvas=@($page.Width,$page.Height)})
                        }
                    }}
                }finally{foreach($page in $pages){$page.Dispose()}}
            }
            if((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $hash){throw '审计改变了原文件。'}
        }catch{$failures.Add([pscustomobject]@{Kind='corpus-execution';File=$file.FullName;Error=$_.Exception.Message})}
    }
    "CORPUS_FILES=$($corpusResults.Count) TOTAL_PAGES=$(($corpusResults|Measure-Object Pages -Sum).Sum) WARNINGS=$($warnings.Count) RENDER_CORPUS=$RenderCorpus"
}
if($InkAudit){"INK_PAGES=$($inkPages.Count) INK_COLLISION_EDGES=$(($inkPages.Result|ForEach-Object{$_.Collisions.Count}|Measure-Object -Sum).Sum) BOX_ONLY_PAIRS=$(($inkPages.Result|Measure-Object BoxOnlyPairs -Sum).Sum)"}
$watch.Stop()
$result=[pscustomobject]@{Assembly=$AssemblyPath;AssemblySHA256=(Get-FileHash -LiteralPath $AssemblyPath).Hash;Mode=$Mode;
    Corpus=$CorpusPath;RenderCorpus=[bool]$RenderCorpus;Milliseconds=$watch.Elapsed.TotalMilliseconds;
    Fixtures=$fixtureResults.ToArray();CorpusResults=$corpusResults.ToArray();Failures=$failures.ToArray();Warnings=$warnings.ToArray();
    InkAuditRequested=[bool]$InkAudit;InkAuditAvailable=$null -ne $inkType;InkPages=$inkPages.ToArray();
    Limits='Defined finite fixtures/current corpus only; alpha overlaps are measured review findings, not automatic music/layout correction or visual/projection acceptance. Line-line joins excluded, glyph/line bounds constrain masks, threshold128 and minimum3px; manual/Portable and non-smart paths require separate compatibility regression.'}
$report=Join-Path $output 'audit.json';$result|ConvertTo-Json -Depth 14|Set-Content -LiteralPath $report -Encoding utf8
"FAILURES=$($failures.Count) REPORT=$report REPORT_SHA256=$((Get-FileHash -LiteralPath $report).Hash)"
if($failures.Count){$failures|Select-Object -First 8|ConvertTo-Json -Depth 6|Write-Output;exit 1}
'EXIT=0'
