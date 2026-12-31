local mp=require 'mp'
local utils=require 'mp.utils'
local session=os.getenv('QUICKMPV_PREVIEW_SESSION')
if not session then return end
local request=utils.join_path(session,'command.json')
local response=utils.join_path(session,'state.json')
local temp=response..'.tmp'
local sequence=0
local aspect=0
local ready=false
mp.register_event('playback-restart',function() ready=true end)
mp.register_event('video-reconfig',function()
    local video=mp.get_property_native('video-params')
    if not video or not video.aspect or mp.get_property_bool('current-tracks/video/albumart',false) then return end
    aspect=video.aspect
    if (video.rotate or 0)%180==90 and aspect>0 then aspect=1/aspect end
end)
mp.add_periodic_timer(.07,function()
    local file=io.open(request,'rb')
    if file then
        local raw=file:read(1024)
        file:close()
        if os.remove(request) then
            local command=raw and utils.parse_json(raw)
            if type(command)=='table' then
                if command.toggle then mp.commandv('cycle','pause') end
                if type(command.mute)=='boolean' then mp.set_property_native('mute',command.mute) end
                if type(command.seek)=='number' and mp.get_property_native('seekable',false) then
                    mp.commandv('seek',math.max(0,math.min(99.95,command.seek)),'absolute-percent+exact')
                end
                sequence=tonumber(command.id) or sequence
            end
        end
    end
    local snapshot={
        paused=mp.get_property_native('pause',false), muted=mp.get_property_native('mute',false),
        seeking=mp.get_property_native('seeking',false),
        seekable=mp.get_property_native('seekable',false),
        duration=mp.get_property_number('duration',0), position=mp.get_property_number('time-pos',0),
        ack=sequence, aspect=aspect, ready=ready,
    }
    local output=io.open(temp,'wb')
    if not output then return end
    output:write(utils.format_json(snapshot))
    output:close()
    if not os.rename(temp,response) then os.remove(temp) end
end)
