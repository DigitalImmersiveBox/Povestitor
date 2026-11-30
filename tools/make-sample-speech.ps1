# Step 1 of building the sample audiobook: reads the three chapters below aloud with the
# Windows text-to-speech voice and saves one WAV per chapter into tools\work.
# Step 2 is the MakeSamples program, which turns these into the books in the Samples folder.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech

$work = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'work'
New-Item -ItemType Directory -Force $work | Out-Null

$chapters = @(
    @{ Title = 'The Radio'; Text = @'
Chapter one. The Radio.
Mara kept the lighthouse at the end of the long grey road. Every evening, when the lamp began to turn, she switched on an old radio and let it talk to the empty rooms.
Most nights it only offered weather and static. But on the first night of autumn, a voice she had never heard before said her name, quite clearly, and then asked if she would like to hear a story.
'@ },
    @{ Title = 'The Storyteller'; Text = @'
Chapter two. The Storyteller.
The voice belonged to nobody she could find. It told her about ships that sailed over the tops of clouds, and about a town where the clocks ran backwards on Sundays.
Each story stopped just before the ending. Mara would lean closer, the kettle would boil over, and the voice would say, gently, that the rest would have to wait until tomorrow.
'@ },
    @{ Title = 'The Last Page'; Text = @'
Chapter three. The Last Page.
On the last night of winter the radio was silent. Mara waited, and then she did something she had not done in years. She opened a notebook and wrote the endings herself.
When she read them aloud, the lamp turned a little more warmly over the water. And far out at sea, on a ship she would never meet, somebody turned up the volume and listened.
The end.
'@ }
)

$format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(44100, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
$voice = New-Object System.Speech.Synthesis.SpeechSynthesizer
$voice.Rate = -1

$number = 0
foreach ($chapter in $chapters) {
    $number++
    $file = Join-Path $work ("{0:00} - {1}.wav" -f $number, $chapter.Title)
    $voice.SetOutputToWaveFile($file, $format)
    $voice.Speak($chapter.Text)
    $voice.SetOutputToNull()
    "{0}  ({1:n0} bytes)" -f $file, (Get-Item $file).Length
}
$voice.Dispose()
