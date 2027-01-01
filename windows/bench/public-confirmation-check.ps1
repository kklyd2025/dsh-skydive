#Requires -Version 7.3
# Run from the plugin root. The isolated test substitutes a counter for submission.
$env:TEMP=$env:TMP=$env:TMPDIR=(Resolve-Path .scratch).Path
foreach($file in @('.scratch/ReceiptPeer.cs','.scratch/LookupCheck.cs','.scratch/LookupCheck.exe')){
 if(Test-Path -LiteralPath $file){throw "existing $file"}
}
try {
$ErrorActionPreference='Stop';$source=Get-Content -Raw windows/DraftButton.cs; if(($source.Split('Confirm(true);').Length -ne 2)){throw 'test stub'};$source.Replace('Confirm(true);','CountApproval(true);')|Set-Content .scratch/ReceiptPeer.cs -Encoding utf8
$framework="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319";$speech=(Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech" -Recurse -Filter System.Speech.dll|Select-Object -First 1).FullName;$sdk="C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd";$sources=Get-ChildItem windows,windows/checks -File -Filter '*.cs';$sources=$sources|Where-Object Name -ne 'DraftButton.cs';@'
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
partial class Dive {
 static int seen;
 static void CountApproval(bool manual){if(manual)seen++;}
 static void Refuse(IValueProvider peer,string value){
  try{peer.SetValue(value);}catch(InvalidOperationException){return;}
  throw new Exception("unexpected receipt");
 }
 public static void ReceiptCheck(){
  var app=new Application();
  bar=(Window)System.Windows.Markup.XamlReader.Parse(System.IO.File.ReadAllText("Bar.xaml"));
  status=(TextBlock)bar.FindName("status");input=(TextBox)bar.FindName("input");
  var button=ReplaceButton(Btn("approve"),new SearchButton(),"approve");
  bar.ShowActivated=false;bar.Opacity=0;bar.IsHitTestVisible=false;bar.ShowInTaskbar=false;bar.Show();
  Panel("detail",true);busy=true;pinned=false;string command;
  var query=WebSearch.Lookup("展览","查展览",out command);
  if(query==null)throw new Exception("test setup");
  task=command;PreviewSearch(seq,query);bar.UpdateLayout();
  var p=(IValueProvider)UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Value);
  var prior=p.Value;
  if(prior=="")throw new Exception("no grant");
  PreviewSearch(seq,query);Refuse(p,prior);
  var live=p.Value;
  Refuse(p,live+"x");
  input.Text="edited";Refuse(p,live);input.Clear();
  reviewingSearch.until=DateTime.UtcNow.AddSeconds(-1);Refuse(p,live);
  PreviewSearch(seq,query);live=p.Value;p.SetValue(live);Refuse(p,live);
  if(seen!=1)throw new Exception("count");
  Console.WriteLine("PASS changed request, altered receipt, input, expired, exact once, replay");
  bar.Close();
 }
}
class LookupCheck{[STAThread] static void Main(){Dive.ReceiptCheck();}}
'@|Set-Content .scratch/LookupCheck.cs -Encoding utf8
& "$framework\csc.exe" /nologo /main:LookupCheck /platform:x64 /codepage:65001 /lib:"$framework\WPF" /r:System.IO.Compression.dll,System.IO.Compression.FileSystem.dll,PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Web.Extensions.dll,UIAutomationClient.dll,UIAutomationProvider.dll,UIAutomationTypes.dll /r:"$sdk" /r:"$speech" /r:"$framework\System.Runtime.dll" /r:"$framework\System.Runtime.InteropServices.WindowsRuntime.dll" /r:System.Windows.Forms.dll,System.Drawing.dll /r:"$framework\System.Runtime.WindowsRuntime.dll" /out:.scratch/LookupCheck.exe @($sources.FullName) windows\bench\checks\SearchFollowCheck.cs windows\bench\checks\HostGuardCheck.cs .scratch\LookupCheck.cs .scratch\ReceiptPeer.cs

if($LASTEXITCODE){throw 'compile'}
& .scratch/LookupCheck.exe
if($LASTEXITCODE){throw 'failed'}
} finally {
 Remove-Item -LiteralPath .scratch/ReceiptPeer.cs,.scratch/LookupCheck.cs,.scratch/LookupCheck.exe -ErrorAction SilentlyContinue
}
