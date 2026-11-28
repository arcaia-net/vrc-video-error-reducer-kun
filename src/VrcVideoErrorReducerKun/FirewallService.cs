using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace VrcVideoErrorReducerKun
{
    public sealed class FirewallService
    {
        private const string RuleName = "VRCVideoErrorReducerKun-yt-dlp-IPv6-Block";
        private const string DisplayName = "VRChat yt-dlp IPv6 Block";
        private const string GroupName = "VRC Video Error Reducer Kun";

        public async Task<FirewallStatus> GetStatusAsync(string targetPath)
        {
            PowerShellResult result = null;
            try
            {
                string firewallProgramPath = PathResolver.ResolveFirewallProgramPath(targetPath);
                result = await PowerShellRunner.RunAsync(BuildStatusScript(targetPath, firewallProgramPath));
                if (result.ExitCode != 0)
                {
                    return StatusError(targetPath, CombineOutput(result));
                }

                return ParseStatus(result.StandardOutput, targetPath);
            }
            catch (Exception ex)
            {
                string details = result == null ? ex.Message : ex.Message + Environment.NewLine + CombineOutput(result);
                return StatusError(targetPath, details);
            }
        }

        private static FirewallStatus StatusError(string targetPath, string details)
        {
            return new FirewallStatus
            {
                Kind = FirewallStatusKind.Error,
                DisplayText = "ファイアウォール設定を確認できませんでした",
                Message = "詳細は実行ログを確認してください。",
                TargetPath = targetPath,
                Details = details
            };
        }

        public async Task EnableAsync(string targetPath)
        {
            if (!File.Exists(targetPath))
            {
                throw new FileNotFoundException("VRChatの動画再生に必要なコンポーネントが見つかりません。", targetPath);
            }

            string firewallProgramPath = PathResolver.ResolveFirewallProgramPath(targetPath);
            PowerShellResult result = await PowerShellRunner.RunAsync(BuildEnableScript(targetPath, firewallProgramPath));
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(CombineOutput(result));
            }
        }

        public async Task DisableAsync()
        {
            PowerShellResult result = await PowerShellRunner.RunAsync(BuildDisableScript());
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(CombineOutput(result));
            }
        }

        private static FirewallStatus ParseStatus(string output, string targetPath)
        {
            string json = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Last();
            var serializer = new JavaScriptSerializer();
            var values = serializer.Deserialize<Dictionary<string, object>>(json);

            return new FirewallStatus
            {
                Kind = ParseKind(GetString(values, "Kind")),
                DisplayText = GetString(values, "DisplayText"),
                Message = GetString(values, "Message"),
                TargetPath = targetPath,
                ComponentExists = GetBool(values, "ComponentExists"),
                ManagedRuleExists = GetBool(values, "ManagedRuleExists"),
                CanEnable = GetBool(values, "CanEnable"),
                CanDisable = GetBool(values, "CanDisable"),
                Details = GetString(values, "Details")
            };
        }

        private static FirewallStatusKind ParseKind(string value)
        {
            FirewallStatusKind kind;
            return Enum.TryParse(value, out kind) ? kind : FirewallStatusKind.Unknown;
        }

        private static string GetString(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : string.Empty;
        }

        private static bool GetBool(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) && value != null && Convert.ToBoolean(value);
        }

        private static string BuildStatusScript(string targetPath, string firewallProgramPath)
        {
            var script = new StringBuilder();
            AppendConstants(script, targetPath, firewallProgramPath);
            AppendRuleLookup(script);
            script.AppendLine(@"
function Get-RuleMismatches($rule, $store) {
  $appFilter = $rule | Get-NetFirewallApplicationFilter
  $addressFilter = $rule | Get-NetFirewallAddressFilter
  $portFilter = $rule | Get-NetFirewallPortFilter
  $profiles = ([string]$rule.Profile) -split '\s*,\s*'
  $missingProfiles = @($ExpectedProfiles | Where-Object { $_ -notin $profiles })
  $remoteAddresses = @($addressFilter.RemoteAddress)
  $checks = [ordered]@{
    Enabled = ($rule.Enabled -eq 'True')
    Direction = ($rule.Direction -eq 'Outbound')
    Action = ($rule.Action -eq 'Block')
    Profile = ($profiles -contains 'Any' -or $missingProfiles.Count -eq 0)
    Program = ($appFilter.Program -eq $FirewallProgramPath)
    LocalAddress = ($addressFilter.LocalAddress -join ',' -eq 'Any')
    RemoteAddress = ($remoteAddresses.Count -eq $IPv6Ranges.Count -and
      @(Compare-Object -ReferenceObject $IPv6Ranges -DifferenceObject $remoteAddresses).Count -eq 0)
    Protocol = ($portFilter.Protocol -eq 'Any')
  }
  foreach ($key in $checks.Keys) {
    if (-not $checks[$key]) { $store + ' の ' + $key + ' が期待値と一致しません。' }
  }
}

function Get-ActivePolicyMismatches {
  $activeRules = @(Get-ManagedRules ActiveStore | Where-Object {
    $_.PolicyStoreSourceType -eq 'Local' -and $_.PolicyStoreSource -eq 'PersistentStore'
  })
  if ($activeRules.Count -ne 1) {
    'ActiveStore でローカルルールの適用を確認できませんでした。'
    return
  }

  $activeRule = $activeRules[0]
  Get-RuleMismatches $activeRule 'ActiveStore'
  # CIM reports Full (1) and may also report InactiveProfile (5) for an unused profile.
  $enforcement = @($activeRule.CimInstanceProperties['EnforcementStatus'].Value)
  if ($activeRule.PrimaryStatus -ne 'OK' -or 1 -notin $enforcement -or
      @($enforcement | Where-Object { $_ -notin 1, 5 }).Count -gt 0) {
    'ActiveStore の適用状態: ' + $activeRule.PrimaryStatus + ' / ' + ($activeRule.EnforcementStatus -join ', ')
  }

  $currentProfiles = @(Get-NetConnectionProfile | ForEach-Object {
    if ($_.NetworkCategory -eq 'DomainAuthenticated') { 'Domain' } else { [string]$_.NetworkCategory }
  } | Sort-Object -Unique)
  if ($currentProfiles.Count -eq 0) {
    '接続中のネットワークプロファイルが見つかりませんでした。'
    return
  }

  $firewallProfiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore -Name $currentProfiles)
  foreach ($profileName in $currentProfiles) {
    $profile = $firewallProfiles | Where-Object { $_.Name -eq $profileName }
    if ($profile.Enabled -ne 'True' -or $profile.AllowLocalFirewallRules -eq 'False') {
      $profileName + ' プロファイルではローカルのファイアウォールルールが適用されません。'
    }
  }
}

$componentExists = Test-Path -LiteralPath $TargetPath -PathType Leaf
$managedRules = @(Get-ManagedRules PersistentStore)
$canDisable = $managedRules.Count -gt 0
$details = @()
$kind = 'NotConfigured'
$displayText = '未設定'
$message = 'ファイアウォール設定はまだ追加されていません。'
if (-not $componentExists) {
  $kind = 'ComponentMissing'
  $displayText = 'コンポーネント未検出'
  $message = 'VRChatの動画再生に必要なコンポーネントが見つかりません。VRChatを一度起動してから、もう一度このアプリを実行してください。'
  $details += ('yt-dlp.exe が見つかりませんでした（検索パス: ' + $TargetPath + '）')
} elseif ($canDisable) {
  $details += @(Get-RuleMismatches $managedRules[0] 'PersistentStore')
  $details += @(Get-ActivePolicyMismatches)
  if ($details.Count -eq 0) {
    $kind = 'Configured'
    $displayText = '設定済み'
    $message = 'IPv6ブロック設定が有効です。'
  } else {
    $kind = 'Incomplete'
    $displayText = '不完全な設定'
    $message = 'ルールの設定内容または現在のネットワークでの適用状態を確認してください。'
  }
}
[pscustomobject]@{
  Kind = $kind
  DisplayText = $displayText
  Message = $message
  ComponentExists = [bool]$componentExists
  ManagedRuleExists = $canDisable
  CanEnable = [bool]$componentExists
  CanDisable = $canDisable
  Details = $details -join [Environment]::NewLine
} | ConvertTo-Json -Compress");
            return script.ToString();
        }

        private static string BuildEnableScript(string targetPath, string firewallProgramPath)
        {
            var script = new StringBuilder();
            AppendConstants(script, targetPath, firewallProgramPath);
            AppendRuleLookup(script);
            script.AppendLine(@"
if (-not (Test-Path -LiteralPath $TargetPath -PathType Leaf)) {
  throw ('対象ファイルが見つかりません: ' + $TargetPath)
}
$ruleSettings = @{
  PolicyStore = 'PersistentStore'
  Name = $RuleName
  Description = ""Blocks outbound IPv6 traffic for the yt-dlp.exe bundled with VRChat.`nTarget: $FirewallProgramPath`nManaged by VRC Video Error Reducer Kun.""
  Direction = 'Outbound'
  Program = $FirewallProgramPath
  LocalAddress = 'Any'
  RemoteAddress = $IPv6Ranges
  Action = 'Block'
  Enabled = 'True'
  Profile = ($ExpectedProfiles -join ',')
  Protocol = 'Any'
}

if (@(Get-ManagedRules PersistentStore).Count -eq 0) {
  New-NetFirewallRule @ruleSettings -DisplayName $DisplayName -Group $GroupName | Out-Null
} else {
  # Set-NetFirewallRule sends these changes as one CIM ModifyInstance operation.
  Set-NetFirewallRule @ruleSettings -NewDisplayName $DisplayName
}");
            return script.ToString();
        }

        private static string BuildDisableScript()
        {
            var script = new StringBuilder();
            script.AppendLine("$RuleName = " + PsQuote(RuleName));
            AppendRuleLookup(script);
            script.AppendLine("Get-ManagedRules PersistentStore | Remove-NetFirewallRule");
            return script.ToString();
        }

        private static void AppendConstants(StringBuilder script, string targetPath, string firewallProgramPath)
        {
            script.AppendLine("$RuleName = " + PsQuote(RuleName));
            script.AppendLine("$DisplayName = " + PsQuote(DisplayName));
            script.AppendLine("$GroupName = " + PsQuote(GroupName));
            script.AppendLine("$TargetPath = " + PsQuote(targetPath));
            script.AppendLine("$FirewallProgramPath = " + PsQuote(firewallProgramPath));
            script.AppendLine("$IPv6Ranges = @('::/1', '8000::/1')");
            script.AppendLine("$ExpectedProfiles = @('Domain', 'Private', 'Public')");
        }

        private static void AppendRuleLookup(StringBuilder script)
        {
            script.AppendLine(@"
function Get-ManagedRules($store) {
  try {
    Get-NetFirewallRule -Name $RuleName -PolicyStore $store -TracePolicyStore:($store -eq 'ActiveStore') -ErrorAction Stop
  } catch {
    if ($_.CategoryInfo.Category -ne 'ObjectNotFound' -or
        $_.FullyQualifiedErrorId -ne 'CmdletizationQuery_NotFound_InstanceID,Get-NetFirewallRule') {
      throw
    }
  }
}");
        }

        private static string PsQuote(string value)
        {
            return "'" + (value ?? string.Empty).Replace("'", "''") + "'";
        }

        private static string CombineOutput(PowerShellResult result)
        {
            return (result.StandardOutput + Environment.NewLine + result.StandardError).Trim();
        }
    }
}
