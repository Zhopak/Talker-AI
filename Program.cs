using NAudio.Wave;
using System.Collections.Generic;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using Vosk;

namespace ConsoleApp1
{
    internal class Program
    {
        static SpeechSynthesizer synth = new SpeechSynthesizer();
        static HttpClient httpClient = new HttpClient();
        static List<Message> chatHistory = new List<Message>();
        static bool isProcessing = false;

        static async Task Main(string[] args)
        {
            Vosk.Model modelPath = new Vosk.Model("C:\\Users\\sefan\\source\\repos\\ConsoleApp1\\vosk-model-small-en-us-0.15");
            var rec = new VoskRecognizer(modelPath, 16000);

            synth.SetOutputToDefaultAudioDevice();
            synth.SelectVoiceByHints(VoiceGender.Female, VoiceAge.Teen);

            try
            {
                synth.SelectVoice("Microsoft Zira Desktop");
            }
            catch { }

            synth.Rate = 2;
            synth.Volume = 100;

            // Приветствие один раз в начале
            var welcomeMessage = "Hello! Let's have a conversation. (Привет! Давай поговорим.)";
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Собеседник: {welcomeMessage}");
            SpeakEnglishOnly("Hello! Let's have a conversation.");

            using (var waveIn = new WaveInEvent())
            {
                waveIn.DeviceNumber = 0;
                waveIn.WaveFormat = new WaveFormat(16000, 1);
                waveIn.BufferMilliseconds = 800;

                waveIn.DataAvailable += async (sender, e) =>
                {
                    if (isProcessing) return;

                    if (rec.AcceptWaveform(e.Buffer, e.BytesRecorded))
                    {
                        string recognizedText = ParseVoskResult(rec.Result());

                        if (!string.IsNullOrEmpty(recognizedText) && recognizedText.Length > 1)
                        {
                            isProcessing = true;
                            Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] Вы: {recognizedText}");

                            // Очень короткая история - только последние 2 обмена
                            if (chatHistory.Count > 4)
                            {
                                chatHistory.RemoveRange(0, 2);
                            }

                            chatHistory.Add(new Message { Role = "user", Content = recognizedText });

                            await Task.Delay(200);

                            string assistantResponse = await GetNaturalResponseAsync();

                            // Всегда добавляем перевод, если его нет
                            if (!assistantResponse.Contains("(") || !assistantResponse.Contains(")"))
                            {
                                assistantResponse = assistantResponse + " (ответ)";
                            }

                            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Собеседник: {assistantResponse}");

                            // Разделяем для истории
                            string englishPart = assistantResponse;
                            int bracketIndex = assistantResponse.IndexOf('(');
                            if (bracketIndex > 0)
                            {
                                englishPart = assistantResponse.Substring(0, bracketIndex).Trim();
                            }

                            chatHistory.Add(new Message { Role = "assistant", Content = englishPart });
                            SpeakEnglishOnly(englishPart);

                            isProcessing = false;
                        }
                    }
                };

                waveIn.StartRecording();
                Console.WriteLine("\nSpeak English... (Press Enter to exit)");
                Console.WriteLine("Говорите по-английски... (Нажмите Enter для выхода)");
                Console.ReadLine();
                waveIn.StopRecording();
            }

            synth.Dispose();
        }

        static string ParseVoskResult(string voskJson)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(voskJson);
                if (doc.RootElement.TryGetProperty("text", out var textElement))
                {
                    return textElement.GetString()?.Trim() ?? "";
                }
            }
            catch
            {
                try
                {
                    int start = voskJson.IndexOf("\"text\" : \"") + 10;
                    if (start >= 10)
                    {
                        int end = voskJson.IndexOf("\"", start);
                        if (end > start)
                        {
                            return voskJson.Substring(start, end - start).Trim();
                        }
                    }
                }
                catch { }
            }
            return "";
        }

        static async Task<string> GetNaturalResponseAsync()
        {
            try
            {
                // УТОЧНЕННЫЙ ПРОМПТ ДЛЯ КОРОТКИХ ОТВЕТОВ
                string systemPrompt = @"You are having a real conversation in English. 
Respond naturally but keep it SHORT - 1-2 sentences maximum (will be spoken aloud).
No emojis, no markdown, just plain conversational English.
Share your thoughts briefly, ask relevant questions.
After your English response, add Russian translation in parentheses.
Example: That's interesting! Tell me more. (Это интересно! Расскажи подробнее.)";

                string dialogHistory = string.Join("\n",
                    chatHistory.Select(m => $"{m.Role}: {m.Content}"));

                string fullPrompt = systemPrompt + "\n\n" + dialogHistory + "\n\nassistant:";

                var requestData = new
                {
                    model = "gemma3:4b",
                    prompt = fullPrompt,
                    stream = false,
                    options = new
                    {
                        temperature = 0.82, // Хороший баланс
                        top_p = 0.85,
                        num_predict = 120, // Уменьшил для более коротких ответов
                        repeat_penalty = 1.15,
                        num_ctx = 2048
                    }
                };

                var jsonContent = JsonSerializer.Serialize(requestData);
                var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

                var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));

                var response = await httpClient.PostAsync(
                    "http://localhost:11434/api/generate", content, cts.Token);

                if (response.IsSuccessStatusCode)
                {
                    var responseJson = await response.Content.ReadAsStringAsync();
                    using JsonDocument doc = JsonDocument.Parse(responseJson);

                    if (doc.RootElement.TryGetProperty("response", out var responseElement))
                    {
                        string answer = responseElement.GetString()?.Trim() ?? "";

                        // Дополнительно обрезаем слишком длинные ответы
                        if (answer.Length > 250)
                        {
                            int cutPoint = Math.Max(
                                answer.LastIndexOf('.', 200),
                                Math.Max(
                                    answer.LastIndexOf('?', 200),
                                    answer.LastIndexOf('!', 200)
                                )
                            );

                            if (cutPoint > 100)
                            {
                                answer = answer.Substring(0, cutPoint + 1);
                            }
                            else
                            {
                                answer = answer.Substring(0, 200) + "...";
                            }
                        }

                        // Убираем смайлики, если вдруг появятся
                        answer = answer.Replace(":)", "").Replace(":(", "").Replace(":D", "")
                                      .Replace(";)", "").Replace(":P", "").Replace("😊", "")
                                      .Replace("😀", "").Replace("🙂", "").Replace("🤔", "");

                        return answer;
                    }
                }

                return "Tell me more. (Расскажи ещё.)";
            }
            catch (TaskCanceledException)
            {
                return "Go on. (Продолжай.)";
            }
            catch (Exception)
            {
                return "I'm listening. (Я слушаю.)";
            }
        }

        static void SpeakEnglishOnly(string englishText)
        {
            if (!string.IsNullOrWhiteSpace(englishText))
            {
                try
                {
                    string cleanText = englishText;
                    int bracketIndex = englishText.IndexOf('(');
                    if (bracketIndex > 0)
                    {
                        cleanText = englishText.Substring(0, bracketIndex).Trim();
                    }

                    synth.Rate = 2;
                    synth.SpeakAsyncCancelAll();
                    synth.SpeakAsync(cleanText);
                }
                catch
                {
                    // Игнорируем ошибки
                }
            }
        }
    }

    public class Message
    {
        public string Role { get; set; } = "";
        public string Content { get; set; } = "";
    }
}