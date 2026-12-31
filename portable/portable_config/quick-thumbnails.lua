local mp = require 'mp'
local utils = require 'mp.utils'
local preview = {}
local width, height, overlay_id = 192, 108, 4
local scratch = os.getenv('TEMP') or os.getenv('TMP')
local engine = mp.command_native({'expand-path','~~exe_dir/mpv.exe'})
local worker_script = mp.command_native({'expand-path','~~/quick-thumb-worker.lua'})
local sequence, active, enabled = 0, nil, false
local data_home = os.getenv('LOCALAPPDATA')
local cache_root = data_home and utils.join_path(data_home,'QuickMPV')
local cache_directory, next_cache_check
local slots = 3072

local function read_frame(path)
    local file = io.open(path, 'rb')
    if not file then return end
    local bytes = file:read(width*height*4+1)
    file:close()
    if bytes and #bytes == width*height*4 then return bytes end
end

local function write(path, data)
    local file = io.open(path, 'wb')
    if not file then return false end
    local success = file:write(data)
    local closed = file:close()
    return success and closed
end

local function replace(path, temporary, data)
    if not write(temporary,data) then os.remove(temporary);return false end
    -- Windows rename cannot replace an existing file. Readers can miss a slot
    -- during replacement, but cannot see an incomplete cache entry.
    os.remove(path)
    local ok = os.rename(temporary,path)
    if not ok then os.remove(temporary) end
    return ok
end

local function disk_cache(now)
    if not cache_root then return end
    if not next_cache_check or now >= next_cache_check then
        next_cache_check = now+1
        local file = io.open(utils.join_path(cache_root,'cache-directory.txt'),'rb')
        local selected = file and file:read(32768)
        if file then file:close() end
        selected = selected and selected:gsub('[\r\n]+$','')
        local absolute = selected and (selected:match('^%a:[/\\]') or selected:match('^[/\\][/\\]'))
        cache_directory = utils.join_path(absolute and selected or cache_root,'seek-previews-v1')
    end
    return cache_directory
end

local function cache_entry(worker, target, directory)
    if not directory then return end
    local key = worker.identity..'\0'..target..'\n'
    local hash = 0
    for i=1,#key do hash = (hash*65599+key:byte(i))%4294967296 end
    return utils.join_path(directory,string.format('frame-%03x.qmf',hash%slots)),key
end

local function cached_frame(path, key)
    if not path then return end
    local file = io.open(path,'rb')
    if not file then return end
    local header = file:read(#key)
    local data = header==key and file:read(width*height*4+1)
    file:close()
    if data and #data==width*height*4 then return data end
end

function preview.hide()
    if not active then return end
    if active.drawn then mp.commandv('overlay-remove', overlay_id) end
    active.drawn = nil
end

local function cleanup(worker, keep_overlay)
    for _,suffix in ipairs({'.request','.request.tmp','.result','.result.tmp','.raw','.raw.tmp'}) do
        os.remove(worker.base..suffix)
    end
    if not keep_overlay then
        os.remove(worker.base..'.bgra')
        os.remove(worker.base..'.next.bgra')
    end
end

local function stop()
    if not active then return end
    preview.hide()
    local worker = active
    active = nil
    if worker.command then mp.abort_async_command(worker.command) else cleanup(worker) end
end

local function start()
    if not enabled or not scratch or not engine or not mp.get_property_native('seekable') then return end
    if not mp.get_property_native('video-params') then return end
    if mp.get_property_native('demuxer-via-network') then return end
    local path = mp.get_property('stream-open-filename') or mp.get_property('path')
    if not path or path:match('^%a[%w+.-]*://') then return end
    if not path:match('^%a:[/\\]') and not path:match('^[/\\]') then
        path = utils.join_path(mp.get_property('working-directory', ''), path)
    end
    local info = utils.file_info(path)
    if not info or not info.is_file then return end
    local track
    for _,candidate in ipairs(mp.get_property_native('track-list',{})) do
        if candidate.type=='video' and candidate.selected and not candidate.albumart and not candidate.external then
            track = candidate.id
            break
        end
    end
    local gamma = mp.get_property('video-params/gamma','')
    if not track or (active and active.path==path and active.track==track and active.gamma==gamma) then return end
    stop()
    sequence = sequence+1
    local base = utils.join_path(scratch, string.format('quickmpv-%d-%d',utils.getpid(),sequence))
    local worker = {base=base,path=path,track=track,gamma=gamma,serial=0,last_request=0,
        identity=table.concat({path,tostring(info.size),tostring(info.mtime),track,gamma},'\0')}
    local tone_map = (gamma=='pq' or gamma=='hlg') and
        'zscale=transfer=linear,format=gbrpf32le,tonemap=hable,zscale=transfer=bt709:primaries=bt709:matrix=bt709,' or ''
    worker.filter = '--vf=lavfi=['..tone_map..'scale=192:108:force_original_aspect_ratio=decrease:force_divisible_by=2:reset_sar=1,pad=192:108:(ow-iw)/2:(oh-ih)/2,format=bgra]'
    active = worker
end

local function start_decoder(worker)
    if worker.command then return true end
    if worker.retry and mp.get_time()<worker.retry then return false end
    worker.command = mp.command_native_async({name='subprocess',playback_only=false,args={engine,
        '--no-config','--no-terminal','--force-window=no','--load-scripts=no','--no-ytdl','--no-audio','--no-sub','--media-controls=no',
        '--pause','--keep-open=always','--hwdec=no','--vid='..worker.track,'--vd-lavc-threads=2','--hr-seek=yes',
        '--demuxer-readahead-secs=0','--demuxer-max-bytes=512KiB','--script='..worker_script,
        '--script-opts-append=quick-thumb-worker-base='..worker.base,worker.filter,
        '--ovc=rawvideo','--of=image2','--ofopts=update=1,atomic_writing=1','--o='..worker.base..'.raw','--',worker.path}},
        function()
            worker.command = nil
            worker.request = nil
            worker.retry = mp.get_time()+1
            cleanup(worker, active==worker)
        end)
    return worker.command~=nil
end

local function decoded_frame(worker, directory, now)
    local request = worker.request
    if not request then return end
    local result = io.open(worker.base..'.result','rb')
    local answer = result and result:read(40)
    if result then result:close() end
    local serial,outcome
    if answer then serial,outcome = answer:match('^(%d+) (%a+)\n$') end
    if tonumber(serial)~=request.serial then
        if now-request.sent>6 and worker.command then mp.abort_async_command(worker.command) end
        return
    end
    os.remove(worker.base..'.result')
    worker.request = nil
    local data = outcome=='ok' and read_frame(worker.base..'.raw')
    if data then
        local path,key = cache_entry(worker,request.target,directory)
        if path then
            local temporary = utils.join_path(directory,string.format('write-%d.tmp',utils.getpid()))
            replace(path,temporary,key..data)
        end
        return data,request.target
    end
    worker.retry = now+.2
end

function preview.set_enabled(value)
    if enabled==value then return end
    enabled=value
    if enabled then start() else stop() end
end

function preview.show(seconds, duration, x, y, display_width, display_height)
    if not active then start() end
    local worker = active
    if not worker then return false end
    -- Nearby pointer positions share a frame, including after window resizing.
    local target = math.min(math.floor(seconds*2+.5)*500,math.max(0,math.floor((duration-.05)*1000)))
    local now = mp.get_time()
    local directory = disk_cache(now)
    local decoded,decoded_target = decoded_frame(worker,directory,now)
    local bytes,frame_target = decoded,decoded_target
    if worker.frame_target~=target and decoded_target~=target and
        (worker.lookup~=target or directory~=worker.lookup_dir) then
        local path,key = cache_entry(worker,target,directory)
        local hit = cached_frame(path,key)
        if hit then bytes,frame_target = hit,target end
        worker.lookup,worker.lookup_dir = target,directory
    end
    if worker.frame_target~=target and frame_target~=target and not worker.request and
        now-worker.last_request>=.04 and start_decoder(worker) then
        worker.serial=worker.serial+1
        if replace(worker.base..'.request',worker.base..'.request.tmp',
            string.format('%d %.3f\n',worker.serial,target/1000)) then
            worker.request = {serial=worker.serial,target=target,sent=now}
            worker.last_request=now
        end
    end

    -- Retain the visible frame until the requested frame is ready.
    if worker.frame and frame_target~=target then bytes=nil end
    local changed = bytes and bytes~=worker.frame
    local image_path = worker.image_path
    if changed then
        local next_path = worker.base..(image_path==worker.base..'.bgra' and '.next.bgra' or '.bgra')
        if write(next_path,bytes) then image_path=next_path else changed=false end
    end
    if not image_path then return false end
    local geometry=table.concat({x,y,display_width,display_height},':')
    if changed or geometry~=worker.drawn then
        local ok=mp.commandv('overlay-add',overlay_id,x,y,image_path,0,'bgra',width,height,width*4,display_width,display_height)
        if ok then
            worker.drawn=geometry
            if changed then worker.frame,worker.image_path=bytes,image_path end
        end
    end
    if bytes and bytes==worker.frame then worker.frame_target=frame_target end
    return worker.drawn~=nil
end

mp.register_event('start-file', stop)
mp.register_event('file-loaded', start)
mp.register_event('end-file', stop)
mp.register_event('shutdown', stop)
mp.observe_property('vid','native',function()
    if active and active.track~=mp.get_property_number('vid') then stop() end
    if mp.get_property_native('video-params') then start() end
end)
mp.observe_property('video-params/gamma','string',function()
    start()
end)

return preview
