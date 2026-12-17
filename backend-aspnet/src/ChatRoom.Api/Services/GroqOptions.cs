namespace ChatRoom.Api.Services;

public sealed class GroqOptions
{
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "llama-3.1-8b-instant";
    public string TtsModel { get; set; } = "canopylabs/orpheus-v1-english";
    public string TtsVoice { get; set; } = "troy";
}
