using System.Text.Json;
using System.Text.Json.Serialization;
using XIVLauncher.Core.Utilities;

namespace XIVLauncher.Login.Client;

public class LoginResponse
{
    [JsonPropertyName("error_type")]
    public int ErrorType { get; set; }

    [JsonPropertyName("return_code")]
    public int ReturnCode { get; set; }

    [JsonPropertyName("data")]
    public LoginResponseData Data { get; set; } = null!;

    public class LoginResponseData
    {
        [JsonPropertyName("failReason")]
        public string FailReason { get; set; } = null!;

        [JsonPropertyName("nextAction")]
        public int NextAction { get; set; }

        [JsonPropertyName("guid")]
        public string Guid { get; set; } = null!;

        [JsonPropertyName("pushMsgSerialNum")]
        public string PushMsgSerialNum { get; set; } = null!;

        [JsonPropertyName("pushMsgSessionKey")]
        public string PushMsgSessionKey { get; set; } = null!;

        [JsonPropertyName("dynamicKey")]
        public string DynamicKey { get; set; } = null!;

        [JsonConverter(typeof(MaskMiddleConverter))]
        [JsonPropertyName("ticket")]
        public string Ticket { get; set; } = null!;

        [JsonConverter(typeof(MaskMiddleConverter))]
        [JsonPropertyName("sndaId")]
        public string SndaID { get; set; } = null!;

        [JsonConverter(typeof(MaskMiddleConverter))]
        [JsonPropertyName("tgt")]
        public string Tgt { get; set; } = null!;

        [JsonConverter(typeof(MaskMiddleConverter))]
        [JsonPropertyName("autoLoginSessionKey")]
        public string QuickLoginSecret { get; set; } = null!;

        [JsonPropertyName("autoLoginMaxAge")]
        public int QuickLoginMaxAge { get; set; }

        [JsonConverter(typeof(MaskMiddleConverter))]
        [JsonPropertyName("inputUserId")]
        public string InputUserID { get; set; } = null!;

        [JsonConverter(typeof(MaskMiddleListConverter))]
        [JsonPropertyName("accountArray")]
        public List<string> AccountArray { get; set; } = null!;

        [JsonConverter(typeof(MaskMiddleListConverter))]
        [JsonPropertyName("sndaIdArray")]
        public List<string> SndaIDArray { get; set; } = null!;

        [JsonPropertyName("flowId")]
        public string? FlowId { get; set; }

        [JsonPropertyName("mobileMask")]
        public string? MobileMask { get; set; }

        [JsonPropertyName("safePhoneTip")]
        public string? SafePhoneTip { get; set; }

        [JsonPropertyName("picUrl")]
        public string? PicUrl { get; set; }

        [JsonPropertyName("checkCodeUrl")]
        public string? CheckCodeUrl { get; set; }

        [JsonPropertyName("gt_url")]
        public string? GtUrl { get; set; }

        [JsonPropertyName("sdg_height")]
        public int? SdgHeight { get; set; }

        [JsonPropertyName("sdg_width")]
        public int? SdgWidth { get; set; }

        [JsonPropertyName("width")]
        public int? Width { get; set; }

        [JsonPropertyName("height")]
        public int? Height { get; set; }

        [JsonPropertyName("captchaParams")]
        public JsonElement? CaptchaParams { get; set; }

        [JsonPropertyName("smsSessionKey")]
        public string? SmsSessionKey { get; set; }

        [JsonPropertyName("checkCodeSessionKey")]
        public string? CheckCodeSessionKey { get; set; }

        [JsonPropertyName("recommendLoginType")]
        public string? RecommendLoginType { get; set; }

        [JsonPropertyName("hasPwdLoginRecord")]
        public string? HasPwdLoginRecord { get; set; }

        [JsonPropertyName("hasCheckCodeLoginRecord")]
        public string? HasCheckCodeLoginRecord { get; set; }

        [JsonPropertyName("bindPhoneStatus")]
        public string? BindPhoneStatus { get; set; }

        [JsonPropertyName("ueFlowId")]
        public string? UeFlowId { get; set; }
    }
}
