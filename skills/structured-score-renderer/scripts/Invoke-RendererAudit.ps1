[CmdletBinding()]
param(
    [ValidateSet('Fixtures','Corpus','Routes','All')][string]$Mode='All',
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
$inkFixtures=[Collections.Generic.List[object]]::new()
$inkFixtureExpected=0
$inkType=$assembly.GetType('ImageColorChanger.Services.OnlineScores.StructuredScoreInkAuditor')
if($InkAudit){"INK_AUDIT_AVAILABLE=$($null -ne $inkType)"}
$watch=[Diagnostics.Stopwatch]::StartNew()

function New-InkPage([int]$width=64,[int]$height=64){
    $type=$assembly.GetType('ImageColorChanger.Services.OnlineScores.StructuredScoreCanvasPage')
    $ctor=$type.GetConstructor($instance,$null,[Type[]]@([int],[int]),$null)
    return $ctor.Invoke(@($width,$height))
}

function New-InkStub([string]$id,[string]$kind,[SkiaSharp.SKRect]$bounds){
    $type=$assembly.GetType('ImageColorChanger.Services.OnlineScores.StructuredScoreCanvasElement')
    $element=[Activator]::CreateInstance($type)
    $type.GetProperty('Id').SetValue($element,$id)
    $type.GetProperty('Kind').SetValue($element,$kind)
    $type.GetProperty('Label').SetValue($element,'synthetic ink control')
    $type.GetProperty('OriginalBounds').SetValue($element,$bounds)
    $type.GetField('Clip',$instance).SetValue($element,$bounds)
    $type.GetField('OutputScale',$instance).SetValue($element,[single]1)
    return $element
}

function New-InkElement([string]$id,[string]$kind,[SkiaSharp.SKRect]$bounds,
    [SkiaSharp.SKRect]$painted,[byte]$alpha=255){
    $element=New-InkStub $id $kind $bounds
    $recorder=[SkiaSharp.SKPictureRecorder]::new()
    $paint=[SkiaSharp.SKPaint]::new()
    try{
        $canvas=$recorder.BeginRecording($bounds)
        $paint.Color=[SkiaSharp.SKColor]::new(255,255,255,$alpha);$paint.IsAntialias=$false
        $canvas.DrawRect($painted,$paint)
        $element.GetType().GetField('Picture',$instance).SetValue($element,$recorder.EndRecording())
        return $element
    }catch{$element.Dispose();throw}finally{$paint.Dispose();$recorder.Dispose()}
}

function Add-InkFixture([string]$name,$result){
    $inkFixtures.Add([pscustomobject]@{Name=$name;Pass=$true;Complete=$result.Complete;
        Collisions=$result.Collisions.Count;BoxCandidates=$result.BoxCandidates;BoxOnlyPairs=$result.BoxOnlyPairs;
        RasterPixels=$result.RasterPixels;LimitReason=$result.LimitReason})
}

# The detector must prove its own sensitivity and limits even in Fixtures-only mode.
# These controls use the owning assembly's page, recording, drawing and Analyze path.
if($InkAudit){
    $inkFixtureExpected=15
    if(!$inkType -or !$inkType.GetMethod('Analyze')){
        $failures.Add([pscustomobject]@{Kind='ink-interface-missing';Error='请求墨迹审计但程序集不提供Analyze；不能跳过后报告成功。'})
    }else{
        $bounds=[SkiaSharp.SKRect]::new(0,0,64,64)
        $square=[SkiaSharp.SKRect]::new(10,10,30,30)
        $controls=@(
            @{Name='ink-glyph-positive';First='note';Second='lyric';Edges=1;Pixels=400},
            @{Name='ink-annotation-glyph-positive';First='note';Second='annotation';Edges=1;Pixels=400},
            @{Name='ink-annotation-line-positive';First='annotation';Second='line';Edges=1;Pixels=400},
            @{Name='ink-annotation-pair-positive';First='annotation';Second='annotation';Edges=1;Pixels=400},
            @{Name='ink-box-only-negative';First='note';Second='annotation';Edges=0;Paint=[SkiaSharp.SKRect]::new(35,10,55,30)},
            @{Name='ink-alpha-negative';First='note';Second='lyric';Edges=0;Alpha=127},
            @{Name='ink-minimum-overlap-negative';First='note';Second='lyric';Edges=0;Paint=[SkiaSharp.SKRect]::new(10,10,11,12)},
            @{Name='ink-line-join-excluded';First='line';Second='arc';Edges=0},
            @{Name='ink-deleted-negative';First='note';Second='lyric';Edges=0;Deleted=$true}
        )
        foreach($spec in $controls){
            $page=New-InkPage
            try{
                $painted=if($spec.ContainsKey('Paint')){$spec.Paint}else{$square}
                $alpha=if($spec.ContainsKey('Alpha')){[byte]$spec.Alpha}else{[byte]255}
                $page.Elements.Add((New-InkElement 'first' $spec.First $bounds $square))
                $page.Elements.Add((New-InkElement 'second' $spec.Second $bounds $painted $alpha))
                if($spec.Deleted){
                    $edit=[Activator]::CreateInstance($assembly.GetType('ImageColorChanger.Services.OnlineScores.StructuredScoreCanvasEdit'))
                    $edit.Deleted=$true;$page.SetEdit('second',$edit)
                }
                $result=$inkType.GetMethod('Analyze').Invoke($null,@($page,$ct))
                if(!$result.Complete -or $result.Collisions.Count -ne $spec.Edges){throw '墨迹阳性/阴性控制不符合预期。'}
                if($spec.ContainsKey('Pixels') -and $result.Collisions[0].Pixels -ne $spec.Pixels){throw '实际重叠像素计数错误。'}
                if($spec.Name -eq 'ink-box-only-negative' -and $result.BoxOnlyPairs -ne 1){throw '矩形空白交叠未被排除。'}
                Add-InkFixture $spec.Name $result
            }catch{$failures.Add([pscustomobject]@{Kind='ink-fixture';Name=$spec.Name;Error=$_.Exception.Message})}
            finally{$page.Dispose()}
        }
        foreach($spec in @(
            @{Name='ink-element-budget';Limit='element-budget'},
            @{Name='ink-neighbor-budget';Limit='neighbor-pair-budget'},
            @{Name='ink-raster-budget';Limit='raster-pixel-budget'},
            @{Name='ink-duplicate-id';Limit='duplicate-element-id'},
            @{Name='ink-invalid-bounds';Limit='invalid-element-bounds'}
        )){
            $page=if($spec.Name -eq 'ink-raster-budget'){New-InkPage 4096 4096}else{New-InkPage}
            try{
                switch($spec.Name){
                    'ink-element-budget' {foreach($i in 0..12000){$page.Elements.Add((New-InkStub "e$i" 'note' $bounds))}}
                    'ink-neighbor-budget' {
                        $tiny=[SkiaSharp.SKRect]::new(10,10,12,12)
                        foreach($i in 0..201){$page.Elements.Add((New-InkElement "e$i" 'note' $tiny $tiny))}
                    }
                    'ink-raster-budget' {
                        $large=[SkiaSharp.SKRect]::new(0,0,4096,4096)
                        $page.Elements.Add((New-InkStub 'first' 'note' $large));$page.Elements.Add((New-InkStub 'second' 'lyric' $large))
                    }
                    'ink-duplicate-id' {$page.Elements.Add((New-InkStub 'same' 'note' $bounds));$page.Elements.Add((New-InkStub 'same' 'lyric' $bounds))}
                    'ink-invalid-bounds' {$page.Elements.Add((New-InkStub 'invalid' 'note' ([SkiaSharp.SKRect]::new([single]::NaN,0,10,10))))}
                }
                $result=$inkType.GetMethod('Analyze').Invoke($null,@($page,$ct))
                if($result.Complete -or $result.LimitReason -ne $spec.Limit){throw '预算/无效输入未返回对应的不完整结果。'}
                Add-InkFixture $spec.Name $result
            }catch{$failures.Add([pscustomobject]@{Kind='ink-fixture';Name=$spec.Name;Error=$_.Exception.Message})}
            finally{$page.Dispose()}
        }
        $page=New-InkPage;$cancel=[Threading.CancellationTokenSource]::new()
        try{
            $cancel.Cancel();$canceled=$false
            try{$null=$inkType.GetMethod('Analyze').Invoke($null,@($page,$cancel.Token))}
            catch{
                $errorCause=$_.Exception
                while($errorCause.InnerException){$errorCause=$errorCause.InnerException}
                if($errorCause -is [OperationCanceledException]){$canceled=$true}else{throw}
            }
            if(!$canceled){throw '取消请求未终止墨迹审计。'}
            $inkFixtures.Add([pscustomobject]@{Name='ink-canceled';Pass=$true;Canceled=$true})
        }catch{$failures.Add([pscustomobject]@{Kind='ink-fixture';Name='ink-canceled';Error=$_.Exception.Message})}
        finally{$page.Dispose();$cancel.Dispose()}
    }
    "INK_FIXTURES=$($inkFixtures.Count) EXPECTED=$inkFixtureExpected"
}

function Assert-CandidateCertificate($plan){
    $property=$plan.GetType().GetProperty('Candidates')
    if(!$property){return $false}
    $table=$plan.Candidates
    if(!$table.Count -or $table.Count -gt $plan.CandidatesMeasured){throw '候选质量表缺失或计数矛盾。'}
    if(@($table|Where-Object{($_.PageCount -lt $plan.PageCount) -or
        ($_.PageCount -eq $plan.PageCount -and $_.SemanticBreaks -lt $plan.SemanticBreaks)}).Count){
        throw '所选计划被同页数更少语义拆分或更少页数的合法候选支配。'
    }
    foreach($candidate in $table){if(![double]::IsFinite($candidate.Badness) -or $candidate.SemanticBreaks -lt 0){throw '候选质量数值无效。'}}
    return $true
}

function New-Plan([string]$source){
    [ImageColorChanger.Services.OnlineScores.AdaptiveScoreLayoutPlanner]::CreatePlan($source,
        [ImageColorChanger.Services.OnlineScores.StructuredScoreLayout]::Paginated,$ct,$false,$style)
}


# Route audit calls the owning parser/state machine and compares literal event sequences.
$routeFixtures=[Collections.Generic.List[object]]::new()
$routeCorpus=[Collections.Generic.List[object]]::new()
if($Mode -in @('Routes','All')){
    $trace=$renderer.GetMethod('TraceLongPageRoute',$flags)
    if(!$trace){throw '原生程序集缺少TraceLongPageRoute；不能跳过路线审计。'}
    $specs=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../references/route-fixtures.json')|ConvertFrom-Json
    foreach($spec in $specs){
        $pages=$null
        try{
            $source="T:路线控制
1=C4/4
"+$spec.Body
            $visits=$null;$errorText=$null
            try{$visits=$trace.Invoke($null,@($source,$ct))}catch{
                $cause=$_.Exception;while($cause.InnerException){$cause=$cause.InnerException};$errorText=$cause.Message
            }
            if($spec.Reject){
                if(!$errorText -or !$errorText.Contains($spec.Reject)){throw '拒绝控制未返回对应原因。'}
                $routeFixtures.Add([pscustomobject]@{Name=$spec.Name;Pass=$true;Rejected=$errorText});continue
            }
            if($errorText){throw $errorText}
            $actual=-join @($visits|Where-Object {$_.Symbol -notmatch '\|' -and $_.Symbol -notin @('8','9')}|ForEach-Object Symbol)
            if($spec.ExpectedVoices){
                foreach($property in $spec.ExpectedVoices.PSObject.Properties){
                    $voiceActual=-join @($visits|Where-Object {$_.Voice -eq [int]$property.Name -and $_.Symbol -notmatch '[|]' -and $_.Symbol -notin @('8','9')}|ForEach-Object Symbol)
                    if($voiceActual -ne $property.Value){throw "声部路线顺序不符：voice=$($property.Name), expected=$($property.Value), actual=$voiceActual"}
                }
                $voiceIds=@($visits|ForEach-Object Voice|Sort-Object -Unique)
                if($voiceIds.Count -ne @($spec.ExpectedVoices.PSObject.Properties).Count){throw '声部身份数量不符。'}
            }elseif($actual -ne $spec.Expected){throw "路线顺序不符：expected=$($spec.Expected), actual=$actual"}
            $document=[ImageColorChanger.Services.OnlineScores.StructuredScoreDocument]::new();$document.Notation=$source
            $document.Layout=[ImageColorChanger.Services.OnlineScores.StructuredScoreLayout]::LongPage
            $document.UseEmbeddedRenderStyle=$true;$document.RenderStyle=[ImageColorChanger.Services.OnlineScores.StructuredScoreRenderStyle]::CreatePreset('standard-4x3-v1')
            $pages=$document.CreateCanvas([SkiaSharp.SKColors]::Black,$ct)
            $lyrics=-join @($pages.Elements|Where-Object Kind -eq 'lyric'|ForEach-Object Label)
            if($spec.ExpectedLyrics -and $lyrics -ne $spec.ExpectedLyrics){throw '歌词访问顺序不符。'}
            if(@($pages.Elements|Where-Object Kind -eq 'note').Count -ne $actual.Length){throw '路线与绘制音符数量不符。'}
            foreach($page in $pages){foreach($e in $page.Elements){
                if($e.Kind -notin @('note','lyric')){continue}
                $b=$e.Bounds($page.GetEdit($e.Id))
                if($b.Left -lt -1 -or $b.Top -lt -1 -or $b.Right -gt $page.Width+1 -or $b.Bottom -gt $page.Height+1){throw '路线控制的正文越界。'}
            }}
            $routeFixtures.Add([pscustomobject]@{Name=$spec.Name;Pass=$true;Route=$actual;Lyrics=$lyrics;Visits=$visits.Count;Pages=$pages.Count})
        }catch{$failures.Add([pscustomobject]@{Kind='route-fixture';Name=$spec.Name;Error=$_.Exception.Message})}
        finally{if($pages){foreach($p in $pages){$p.Dispose()}}}
    }
    if($RenderCorpus){
        $files=@(Get-ChildItem -LiteralPath $CorpusPath -Filter '*.cscore' -File|Sort-Object FullName)
        if($MaxFiles -gt 0){$files=@($files|Select-Object -First $MaxFiles)}
        if(!$files.Count){throw '路线语料为空。'}
        foreach($file in $files){
            $pages=$null
            try{
                $hash=(Get-FileHash -LiteralPath $file.FullName).Hash
                $d=[ImageColorChanger.Services.OnlineScores.StructuredScoreDocument]::Read($file.FullName)
                $d.Layout=[ImageColorChanger.Services.OnlineScores.StructuredScoreLayout]::LongPage;$d.CanvasEdits=$null
                $d.UseEmbeddedRenderStyle=$true;$d.RenderStyle=[ImageColorChanger.Services.OnlineScores.StructuredScoreRenderStyle]::CreatePreset('standard-4x3-v1')
                $visits=$trace.Invoke($null,@($d.Notation,$ct))
                $pages=$d.CreateCanvas([SkiaSharp.SKColors]::Black,$ct)
                $expected=@($visits|Where-Object {$_.Symbol -notmatch '\|' -and $_.Symbol -notin @('8','9')}).Count
                $actual=@($pages.Elements|Where-Object Kind -eq 'note').Count
                if($expected -ne $actual){throw '源事件访问数与绘制音符数不一致。'}
                if((Get-FileHash -LiteralPath $file.FullName).Hash -ne $hash){throw '路线审计改变了原谱。'}
                foreach($p in $pages){foreach($e in $p.Elements){
                    if($e.Kind -notin @("note","lyric")){continue}
                    $b=$e.Bounds($p.GetEdit($e.Id))
                    if($b.Left -lt -1 -or $b.Top -lt -1 -or $b.Right -gt $p.Width+1 -or $b.Bottom -gt $p.Height+1){throw "长页正文越界"}
                }}
                if($InkAudit){foreach($p in $pages){
                    $ink=$inkType.GetMethod('Analyze').Invoke($null,@($p,$ct))
                    $inkPages.Add([pscustomobject]@{File=$file.FullName;Result=$ink})
                    if(!$ink.Complete){throw '路线墨迹审计不完整。'}
                    if($ink.Collisions.Count){$warnings.Add([pscustomobject]@{Kind='route-ink-review';File=$file.FullName;Collisions=$ink.Collisions})}
                }}
                $routeCorpus.Add([pscustomobject]@{File=$file.FullName;SHA256=$hash;Status='Rendered';Visits=$visits.Count;Notes=$actual;Height=$pages[0].Height;Route=$visits})
            }catch{
                $cause=$_.Exception;while($cause.InnerException){$cause=$cause.InnerException}
                $routeCorpus.Add([pscustomobject]@{File=$file.FullName;Status='Rejected';Error=$cause.Message})
                $warnings.Add([pscustomobject]@{Kind='route-unsupported-review';File=$file.FullName;Error=$cause.Message})
            }finally{if($pages){foreach($p in $pages){$p.Dispose()}}}
        }
    }
    "ROUTE_FIXTURES=$($routeFixtures.Count) EXPECTED=$($specs.Count) ROUTE_CORPUS=$($routeCorpus.Count) REJECTED=$(@($routeCorpus|Where-Object Status -eq 'Rejected').Count)"
}
if($Mode -in @('Fixtures','All')){
    # PowerShell -and/-or must not weaken the page-count-first certificate.
    Add-Type -TypeDefinition 'public sealed class RendererCertificateControl { public object[] Candidates {get;set;} public int CandidatesMeasured {get;set;} public int PageCount {get;set;} public int SemanticBreaks {get;set;} }'
    foreach($spec in @(
        @{Name='certificate-fewer-pages-more-breaks';Pages=2;Breaks=0;OtherPages=1;OtherBreaks=5;Reject=$true},
        @{Name='certificate-same-pages-fewer-breaks';Pages=2;Breaks=1;OtherPages=2;OtherBreaks=0;Reject=$true},
        @{Name='certificate-more-pages-fewer-breaks';Pages=1;Breaks=5;OtherPages=2;OtherBreaks=0;Reject=$false}
    )){
        try{
            $control=[RendererCertificateControl]::new();$control.PageCount=$spec.Pages;$control.SemanticBreaks=$spec.Breaks
            $control.CandidatesMeasured=1;$control.Candidates=@([pscustomobject]@{PageCount=$spec.OtherPages;SemanticBreaks=$spec.OtherBreaks;Badness=0.0})
            $rejected=$false;try{$null=Assert-CandidateCertificate $control}catch{
                if($_.Exception.Message -notlike '所选计划被*'){throw};$rejected=$true
            }
            if($rejected -ne $spec.Reject){throw '候选证书未遵守最少页数优先。'}
            $fixtureResults.Add([pscustomobject]@{Name=$spec.Name;Kind='certificate-control';Pass=$true})
        }catch{$failures.Add([pscustomobject]@{Kind='certificate-control';Name=$spec.Name;Error=$_.Exception.Message})}
    }
    if($InkAudit -and $inkType){foreach($spec in @(
        @{Name='repeat-label-with-lyrics';Body="Q:1234|||`"ff:Fine`"`nC:主恩常在`nQ:5671|`nC:因主得福"},
        @{Name='repeat-label-without-lyrics';Body="Q:1234|||`"ff:Fine`""},
        @{Name='repeat-label-neighbor-signature';Body="Q:1234|5671|2---`"d:D`"|`"ff:D.S.`"`nC:主恩常在因主得福爱///";CheckAnnotationPairs=$true}
    )){
        $pages=$null
        try{
            $draft=[ImageColorChanger.Services.OnlineScores.StructuredScoreDocument]::new()
            $draft.Notation="T:重复文字反例`n1=C4/4`n"+$spec.Body;$original=$draft.Notation
            $draft.GetType().GetProperty('RenderStyleOverride',$instance).SetValue($draft,$style.Clone())
            $draft.GetType().GetProperty('RenderChordsOverride',$instance).SetValue($draft,$false)
            $draft.Layout=[ImageColorChanger.Services.OnlineScores.StructuredScoreLayout]::Paginated
            $pages=$draft.CreateCanvas([SkiaSharp.SKColors]::Black,$ct);$letters=0
            foreach($page in $pages){
                $letters+=@($page.Elements|Where-Object Kind -eq 'annotation').Count
                $ink=$inkType.GetMethod('Analyze').Invoke($null,@($page,$ct))
                if(!$ink.Complete -or @($ink.Collisions|Where-Object {
                    ($_.FirstKind -eq 'annotation' -and $_.SecondKind -eq 'lyric') -or
                    ($_.SecondKind -eq 'annotation' -and $_.FirstKind -eq 'lyric')
                }).Count){throw '反复文字仍压到歌词或审计不完整。'}
                if($spec.CheckAnnotationPairs -and @($ink.Collisions|Where-Object {
                    $_.FirstKind -eq 'annotation' -and $_.SecondKind -eq 'annotation'
                }).Count){throw '反复文字仍与邻近调号注释接触。'}
            }
            if($letters -lt 4 -or $draft.Notation -ne $original){throw '反复文字或原谱内容丢失。'}
            $fixtureResults.Add([pscustomobject]@{Name=$spec.Name;Kind='repeat-label';Pass=$true;AnnotationLetters=$letters})
        }catch{$failures.Add([pscustomobject]@{Kind='repeat-label';Name=$spec.Name;Error=$_.Exception.Message})}
        finally{if($pages){foreach($page in $pages){$page.Dispose()}}}
    }}
    if($InkAudit -and $inkType){
        $annotationControls=@(
            @{Name='annotation-fermata-high-octave';Body='Q:1g"yc:"---|2gg---|';Letters=1},
            @{Name='annotation-chorus-high-octave';Body='Q:1g"副歌"---|2gg---|';Letters=2},
            @{Name='annotation-coda-bar';Body='Q:1234|&ty5671|';Letters=1},
            @{Name='annotation-key-meter-bar';Body='Q:1234|5g"d:D""p:6/8"---|';Letters=4},
            @{Name='annotation-arc-meter';Body='Q:(1g"p:6/8"---|2gg)---|';Letters=3},
            @{Name='annotation-arc-adjacent-bar-meter';Body='Q:1234|"p:4/4"(5g---|6gg)---|';Letters=3},
            @{Name='annotation-recorded-generic-mark';Body='Q:1g&fine---|2g&cy---|';Letters=2},
            @{Name='annotation-multi-voice';Body="Q:1g`"副歌`"---|2gg---|`nC:主/爱/`nQ2:3g---|4gg---|`nC:恩/常/";Letters=2}
        )
        foreach($spec in $annotationControls){
            $pages=$null
            try{
                $draft=[ImageColorChanger.Services.OnlineScores.StructuredScoreDocument]::new()
                $draft.Notation="T:注释墨迹反例`n1=C4/4`n"+$spec.Body;$original=$draft.Notation
                $draft.GetType().GetProperty('RenderStyleOverride',$instance).SetValue($draft,$style.Clone())
                $draft.GetType().GetProperty('RenderChordsOverride',$instance).SetValue($draft,$false)
                $draft.Layout=[ImageColorChanger.Services.OnlineScores.StructuredScoreLayout]::Paginated
                $pages=$draft.CreateCanvas([SkiaSharp.SKColors]::Black,$ct);$letters=0
                foreach($page in $pages){
                    $letters+=@($page.Elements|Where-Object Kind -eq 'annotation').Count
                    $ink=$inkType.GetMethod('Analyze').Invoke($null,@($page,$ct))
                    if(!$ink.Complete -or @($ink.Collisions|Where-Object {
                        $_.FirstKind -eq 'annotation' -or $_.SecondKind -eq 'annotation'
                    }).Count){throw '共享注释仍碰到正文、线条或其它注释。'}
                }
                if($letters -lt $spec.Letters -or $draft.Notation -ne $original){throw '注释未录入或原谱内容丢失。'}
                $fixtureResults.Add([pscustomobject]@{Name=$spec.Name;Kind='annotation-clearance';Pass=$true;AnnotationElements=$letters})
            }catch{$failures.Add([pscustomobject]@{Kind='annotation-clearance';Name=$spec.Name;Error=$_.Exception.Message})}
            finally{if($pages){foreach($page in $pages){$page.Dispose()}}}
        }
    }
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
    RouteFixtures=$routeFixtures.ToArray();RouteCorpus=$routeCorpus.ToArray();
    InkAuditRequested=[bool]$InkAudit;InkAuditAvailable=$null -ne $inkType;InkPages=$inkPages.ToArray();
    InkFixtures=$inkFixtures.ToArray();InkSelfTestsExpected=$inkFixtureExpected;
    InkSelfTestsComplete=[bool]($InkAudit -and $inkFixtures.Count -eq $inkFixtureExpected);
    Limits='Defined finite fixtures/current corpus only; alpha overlaps are measured review findings, not automatic music/layout correction or visual/projection acceptance. Line-line joins excluded, glyph/line bounds constrain masks, threshold128 and minimum3px; manual/Portable and non-smart paths require separate compatibility regression.'}
$report=Join-Path $output 'audit.json';$result|ConvertTo-Json -Depth 14|Set-Content -LiteralPath $report -Encoding utf8
"FAILURES=$($failures.Count) REPORT=$report REPORT_SHA256=$((Get-FileHash -LiteralPath $report).Hash)"
if($failures.Count){$failures|Select-Object -First 8|ConvertTo-Json -Depth 6|Write-Output;exit 1}
'EXIT=0'
