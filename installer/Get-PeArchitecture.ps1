# YRT-GPT. Read PE/CLR headers without loading or executing the input.
function Get-PeArchitecture([string]$Path){
    $stream=[IO.File]::OpenRead([IO.Path]::GetFullPath($Path))
    $reader=New-Object IO.BinaryReader($stream)
    try{
        if($reader.ReadUInt16() -ne 0x5a4d){throw 'Input is not an MZ executable.'}
        $stream.Position=0x3c;$pe=$reader.ReadInt32()
        if($pe -lt 64 -or $pe -gt $stream.Length-24){throw 'Invalid PE header location.'}
        $stream.Position=$pe
        if($reader.ReadUInt32() -ne 0x00004550){throw 'Input has no PE signature.'}
        $machine=$reader.ReadUInt16();$sections=$reader.ReadUInt16()
        $stream.Position=$pe+20;$optionalSize=$reader.ReadUInt16()
        $optional=$pe+24;$stream.Position=$optional;$magic=$reader.ReadUInt16()
        if($magic -eq 0x10b){$directories=$optional+96}elseif($magic -eq 0x20b){$directories=$optional+112}else{throw 'Unsupported PE optional header.'}
        $stream.Position=$directories+14*8;$clrRva=$reader.ReadUInt32();$clrSize=$reader.ReadUInt32()
        $managed=$clrRva -ne 0 -and $clrSize -ge 20;$flags=0
        if($managed){
            $sectionTable=$optional+$optionalSize;$clrOffset=$null
            for($i=0;$i -lt $sections;$i++){
                $stream.Position=$sectionTable+$i*40+8
                $virtualSize=$reader.ReadUInt32();$virtualAddress=$reader.ReadUInt32();$rawSize=$reader.ReadUInt32();$rawOffset=$reader.ReadUInt32()
                if($clrRva -ge $virtualAddress -and $clrRva -lt $virtualAddress+[Math]::Max($virtualSize,$rawSize)){$clrOffset=$rawOffset+($clrRva-$virtualAddress);break}
            }
            if($null -eq $clrOffset -or $clrOffset+20 -gt $stream.Length){throw 'Invalid CLR header location.'}
            $stream.Position=$clrOffset+16;$flags=$reader.ReadUInt32()
        }
        $nativeArchitecture=switch($machine){0x14c{'x86'}0x8664{'x64'}0xaa64{'arm64'}default{'unknown'}}
        $anyCpu=$managed -and $machine -eq 0x14c -and ($flags -band 1) -ne 0 -and ($flags -band 2) -eq 0 -and ($flags -band 0x20000) -eq 0
        return [pscustomobject]@{machine=('0x{0:X4}' -f $machine);nativeArchitecture=$nativeArchitecture;managed=$managed;clrFlags=$flags;anyCpu=$anyCpu;executionArchitecture=$(if($anyCpu){'AnyCPU'}else{$nativeArchitecture})}
    }finally{$reader.Dispose();$stream.Dispose()}
}
