// SPDX-License-Identifier: GPL-3.0-only
// Optional regeneration with the reference FLAC encoder. Tests use the checked-in
// clips, need no external encoder, and never pass these samples to an output device.
// To regenerate the four-second synthetic VBR sweep in this directory, run
// ffmpeg -f lavfi -i "aevalsrc=0.35*sin(2*PI*(300*t+35*t*t)):s=48000:d=4" -c:a libmp3lame -q:a 3 -ar 48000 -ac 2 -map_metadata -1 -id3v2_version 0 seek-sweep.mp3
// ffmpeg -f lavfi -i "sine=frequency=400:sample_rate=22050:duration=1" -c:a libmp3lame -b:a 48k -ac 1 -map_metadata -1 -id3v2_version 0 seek-mono.mp3
const {spawnSync}=require('node:child_process');
const {join}=require('node:path');
const encoder=process.argv[2] || 'flac';
for (const [rate,bits] of [[44100,16],[48000,24],[96000,24],[192000,24]]) {
  const bytes=bits/8, frames=rate+8191;
  const samples=Buffer.alloc(frames*2*bytes);
  for(let i=0; i<frames; i++) {
    const scale=2**(bits-16);
    samples.writeIntLE(((i*5)%4093-2046)*scale+(i%scale), 2*i*bytes, bytes);
    samples.writeIntLE(((i*3)%3559-1779)*scale-(i%scale), (2*i+1)*bytes, bytes);
  }
  const run=spawnSync(encoder,['--silent','--verify','--no-padding','--no-seektable',
    '--force-raw-format','--endian=little','--sign=signed','--channels=2',
    '--bps='+bits,'--sample-rate='+rate,'--input-size='+samples.length,
    '-o',join(__dirname,'seek-'+rate+'.flac'),'-'],{input:samples,windowsHide:true});
  if(run.error || run.status!==0)throw run.error||Error(run.stderr.toString());
}
