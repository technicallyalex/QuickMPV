-- QuickMPV: original QuickTime-inspired playback UI. MIT license.
local mp = require 'mp'
local utils = require 'mp.utils'
local assdraw = require 'mp.assdraw'
local function load_module(name)
    return dofile(mp.command_native({'expand-path','~~/'..name..'.lua'}))
end
local settings = load_module('quick-settings')
local thumbnail = load_module('quick-thumbnails')
local panel = load_module('quick-panel')
local layout = load_module('quick-layout')
local launch_browser = load_module('quick-browser')
local function browse() launch_browser(settings.theme) end
local access = load_module('quick-access')
local audio = load_module('quick-audio')
local stats = load_module('quick-stats')
local theme = settings.themes[settings.theme]
mp.set_property('options/background-color',theme.background_rgb)
-- Reinstalls retain mpv.conf. Apply the title-bar option for older installations too.
local custom_title = mp.set_property_native('options/title-bar',false) ~= nil
settings.apply_audio_mode = function(value) return audio.set_enabled(value=='mix') end
settings.apply_audio_mode(settings.get('audio-mode'))
thumbnail.set_enabled(settings.thumbnails)
local overlay = mp.create_osd_overlay('ass-events')
local W,H = 1200,720
local CAPTION_HEIGHT = 26
local TITLE_HEIGHT = CAPTION_HEIGHT + 8
local caption_drag
local mx,my = -1,-1
local regions = {}
local first_active_region = 1
local last_move = mp.get_time()
local dragging,menu,dialog = nil,false,false
local menu_anchor
local pressed,pending_pause
local native_press,hide_seek_preview = false,false
local alpha = 0
local render, show_accessible_controls
local keys_active = false
local preference_keys = {
    TAB='tab', ['Shift+TAB']='shift-tab', UP='up', DOWN='down', LEFT='left', RIGHT='right',
    HOME='home', END='end', ENTER='activate', SPACE='activate',
    ['Shift+LEFT']='ignore', ['Shift+RIGHT']='ignore',
}
local function sync_preference_keys()
    if keys_active==panel.open then return end
    keys_active=panel.open
    for key,action in pairs(preference_keys) do
        local name='prefs-key-'..key
        if keys_active then
            mp.add_forced_key_binding(key,name,function()
                if panel.open then panel.key(settings,action);render() end
            end)
        else mp.remove_key_binding(name) end
    end
end
local function windows_mouse_state()
    if package.config:sub(1,1)~='\\' then return end
    local ok,pressed_button=pcall(function()
        local ffi=require 'ffi'
        ffi.cdef[[short GetAsyncKeyState(int vKey); int GetSystemMetrics(int index);]]
        local user32=ffi.load('user32')
        return function()
            local primary=user32.GetSystemMetrics(23)==0 and 1 or 2 -- SM_SWAPBUTTON
            return user32.GetAsyncKeyState(primary)<0
        end
    end)
    if ok then return pressed_button end
end
local primary_mouse_down=windows_mouse_state()
local function cancel_drag()
    dragging,caption_drag,pressed=nil,nil,nil
    native_press=false
end
local function cancel_pending_pause()
    if pending_pause then pending_pause:kill();pending_pause=nil end
end
local function prop(n,d) return mp.get_property_number(n,d or 0) end
local function bool(n) return mp.get_property_native(n,false) end
local function clamp(v,a,b) return math.max(a,math.min(b,v)) end
local function escape(s) return tostring(s):gsub('\\','\\'..'\239\187\191'):gsub('{','\\{'):gsub('\n',' ') end
local function time(t)
    t=math.max(0,math.floor(t or 0))
    if t>=3600 then return string.format('%d:%02d:%02d',math.floor(t/3600),math.floor(t/60)%60,t%60) end
    return string.format('%d:%02d',math.floor(t/60),t%60)
end
local function open_file()
    if dialog then return end
    dialog=true
    local path=mp.command_native({'expand-path','~~/open-file.ps1'})
    mp.command_native_async({name='subprocess',args={'powershell.exe','-NoProfile','-STA','-ExecutionPolicy','Bypass','-WindowStyle','Hidden','-File',path},capture_stdout=true,capture_stderr=true,playback_only=false},function(ok,result)
        dialog=false
        if ok and result and result.status==0 and result.stdout:match('%S') then
            local files=utils.parse_json(result.stdout:gsub('^\239\187\191',''))
            if type(files)=='table' then
                for i,file in ipairs(files) do mp.commandv('loadfile',file,i==1 and 'replace' or 'append') end
            else
                mp.osd_message('Could not read the file selection. Drop a file into this window.',4)
            end
        elseif not ok or (result and result.status~=0) then mp.osd_message('Could not open file picker. Drop a file into this window.',4) end
        last_move=mp.get_time()
    end)
end
local function hit()
    for i=#regions,first_active_region,-1 do
        local r=regions[i]
        if mx>=r.x and mx<=r.x+r.w and my>=r.y and my<=r.y+r.h then return r end
    end
end
local function region(id,x,y,w,h,label,fn,slide)
    local r={id=id,x=x,y=y,w=w,h=h,label=label,fn=fn,slide=slide}
    regions[#regions+1]=r
    return mx>=x and mx<=x+w and my>=y and my<=y+h
end
local a
local function shape(path,color,opacity,blur)
    local edge=blur and '\\blur'..blur or ''
    a:new_event(); a:append(string.format('{\\an7\\pos(0,0)\\bord0\\shad0%s\\1c&H%s&\\1a&H%02X&}',edge,color,clamp((opacity or 0)+alpha,0,255)))
    a:draw_start(); a:append('{\\p1}'..path); a:draw_stop()
end
local function rect(x,y,w,h,r,color,opacity,blur)
    local k=.55228475; r=math.min(r,w/2,h/2)
    shape(string.format('m %f %f l %f %f b %f %f %f %f %f %f l %f %f b %f %f %f %f %f %f l %f %f b %f %f %f %f %f %f l %f %f b %f %f %f %f %f %f',x+r,y,x+w-r,y,x+w-r+k*r,y,x+w,y+r-k*r,x+w,y+r,x+w,y+h-r,x+w,y+h-r+k*r,x+w-r+k*r,y+h,x+w-r,y+h,x+r,y+h,x+r-k*r,y+h,x,y+h-r+k*r,x,y+h-r,x,y+r,x,y+r-k*r,x+r-k*r,y,x+r,y),color,opacity,blur)
end
local function circle(x,y,r,c,op) rect(x-r,y-r,r*2,r*2,r,c,op) end
-- Trace of the three swept edges and play mark in QuickMPV.ico, in source coordinates.
local logo_path = 'm 807 159 l 864 186 b 764 197 655 253 551 324 b 503 357 463 389 492 423 '
    ..'b 505 433 537 448 555 458 l 855 629 b 944 674 987 766 989 881 '
    ..'b 988 929 979 974 963 1016 l 883 1076 b 937 1000 956 900 948 821 '
    ..'b 940 744 897 699 853 679 b 834 669 816 674 797 684 l 447 897 '
    ..'b 339 965 213 899 139 811 l 115 707 b 167 797 258 880 346 886 '
    ..'b 398 890 430 872 430 841 l 429 447 b 425 350 475 316 551 267 '
    ..'b 653 201 738 169 807 159'
local function draw_logo(x,y,r)
    circle(x,y,r,theme.track)
    circle(x,y,r*.965,theme.on_accent)
    local scale=r*.965/516
    local mark=logo_path:gsub('(%d+) (%d+)',function(px,py)
        return string.format('%.3f %.3f',x+(tonumber(px)-621)*scale,y+(tonumber(py)-637)*scale)
    end)
    shape(mark,theme.accent)
end
local function text(x,y,s,size,c,align,weight)
    a:new_event(); a:append(string.format('{\\an%d\\pos(%f,%f)\\fnSegoe UI\\fs%d\\b%d\\bord0\\shad0\\1c&H%s&\\1a&H%02X&}%s',align or 5,x,y,size,weight or 0,c or theme.text,alpha,escape(s)))
end
local function triangle(x,y,size,right,c)
    local d=right and 1 or -1
    shape(string.format('m %f %f l %f %f %f %f',x-d*size*.42,y-size*.6,x+d*size*.6,y,x-d*size*.42,y+size*.6),c or theme.text)
end
local function icon(kind,x,y,c,backdrop)
    c=c or theme.text
    if kind=='play' then triangle(x,y,20,true,c)
    elseif kind=='pause' then rect(x-8,y-12,5,24,1,c);rect(x+3,y-12,5,24,1,c)
    elseif kind=='back' or kind=='next' then
        local d=kind=='next'; triangle(x-5,y,12,d,c);triangle(x+5,y,12,d,c)
    elseif kind=='volume' then
        shape(string.format('m %d %d l %d %d %d %d %d %d %d %d %d %d',x-10,y-4,x-5,y-4,x+1,y-10,x+1,y+10,x-5,y+4,x-10,y+4),c)
        text(x+8,y,bool('mute') and '×' or ')',18,c)
    elseif kind=='full' then
        for _,p in ipairs({{x-10,y-10,1,1},{x+10,y-10,-1,1},{x-10,y+10,1,-1},{x+10,y+10,-1,-1}}) do
            rect(p[1]+(p[3]<0 and -7 or 0),p[2],8,2,0,c); rect(p[1],p[2]+(p[4]<0 and -7 or 0),2,8,0,c)
        end
    elseif kind=='more' then for i=-1,1 do circle(x+i*6,y,1.6,c) end
    elseif kind=='screen' or kind=='captions' then
        rect(x-12,y-9,24,18,3,c);rect(x-10,y-7,20,14,2,backdrop or theme.panel)
        if kind=='captions' then
            rect(x-7,y+1,5,2,1,c);rect(x,y+1,7,2,1,c);rect(x-7,y+4,14,2,1,c)
        else rect(x-6,y+11,12,2,1,c) end
    elseif kind=='gear' then
        for i=0,7 do
            local angle=i*math.pi/4
            circle(x+10*math.cos(angle),y+10*math.sin(angle),2.6,c)
        end
        circle(x,y,10,c);circle(x,y,4,backdrop or theme.panel)
    elseif kind=='close' then
        for i=-5,5 do circle(x+i,y+i,1.15,c);circle(x+i,y-i,1.15,c) end
    elseif kind=='minimize' then rect(x-6,y+4,12,1.6,.8,c)
    elseif kind=='maximize' then
        rect(x-6,y-6,12,12,1,c);rect(x-4.5,y-4.5,9,9,0,backdrop or theme.panel)
    elseif kind=='restore' then
        local fill=backdrop or theme.panel
        rect(x-3,y-7,11,11,1,c);rect(x-1.5,y-5.5,8,8,0,fill)
        rect(x-7,y-3,11,11,1,c);rect(x-5.5,y-1.5,8,8,0,fill)
    elseif kind=='appearance' then
        circle(x,y,10,c);circle(x,y,8,backdrop or theme.panel)
        shape(string.format('m %f %f b %f %f %f %f %f %f b %f %f %f %f %f %f l %f %f',
            x,y-9,x-5,y-9,x-9,y-5,x-9,y,x-9,y+5,x-5,y+9,x,y+9,x,y-9),c)
    elseif kind=='chevron' or kind=='chevron-left' then
        local direction=kind=='chevron' and 1 or -1
        for i=-4,4 do circle(x+direction*(2-math.abs(i)),y+i,1.15,c) end
    end
end
local function button(id,x,y,w,h,label,fn,kind)
    local hover=region(id,x,y,w,h,label,fn)
    if hover then rect(x,y,w,h,6,theme.hover) end
    icon(kind,x+w/2,y+h/2)
end
local function cycle_speed()
    local speeds={.5,.75,1,1.25,1.5,2}
    local current=prop('speed',1)
    for _,s in ipairs(speeds) do if s>current+.01 then mp.set_property_number('speed',s);return end end
    mp.set_property_number('speed',.5)
end
local panel_ui = {rect=rect,text=text,region=region,button=button,icon=icon,circle=circle,theme=theme}
local function toggle_stats()
    stats.enabled=not stats.enabled
    menu=false
end

local function toggle_audio_mix()
    local enabled=not audio.enabled
    local ok,message=audio.set_enabled(enabled)
    menu=false
    if not ok then
        audio.set_enabled(not enabled)
        mp.osd_message(message or 'Could not change audio track mode',3)
    elseif enabled and audio.count==0 then
        mp.osd_message('Mix all tracks enabled. This file has fewer than two audio tracks.',3)
    end
end
local function toggle_preferences()
    menu = false
    cancel_drag()
    cancel_pending_pause()
    panel.toggle(settings)
end

local function toggle_maximize()
    local next_state=bool('window-maximized') and 'no' or 'yes'
    mp.command_native_async({'set','window-maximized',next_state})
end

local playback = {
    speed=cycle_speed, mix=toggle_audio_mix, stats=toggle_stats,
    maximize=function() toggle_maximize();menu=false end,
    play=function() if not bool('idle-active') then mp.commandv('cycle','pause') end end,
    mute=function() mp.commandv('cycle','mute') end,
    fullscreen=function() mp.commandv('cycle','fullscreen') end,
    loop=function() mp.commandv('cycle-values','loop-file','inf','no') end,
    subtitles=function() mp.commandv('cycle','sub') end,
    audio=function()
        if audio.count>1 then audio.set_enabled(false) end
        mp.commandv('cycle','audio')
    end,
    previous=function() mp.commandv('playlist-prev','weak') end,
    next=function() mp.commandv('playlist-next','weak') end,
    actual=function() mp.set_property_number('window-scale',1);menu=false end,
    ontop=function() mp.commandv('cycle','ontop') end,
}
local function playback_options()
    local subtitle=mp.get_property('sid','no')
    return {
        {'speed','Playback speed',string.format('%g×',prop('speed',1))},
        {'loop','Loop',mp.get_property('loop-file')=='no' and 'Off' or 'On'},
        {'audio','Audio track',audio.count>1 and 'Mixed' or mp.get_property('aid','Auto')},
        {'mix','Mix all audio tracks',audio.enabled and 'On' or 'Off'},
        {'subtitles','Subtitles',subtitle=='no' and 'Off' or subtitle},
        {'previous','Previous file',''}, {'next','Next file',''}, {'actual','Actual size',''},
        {'maximize',bool('window-maximized') and 'Restore window' or 'Maximize window',''},
        {'ontop','Always on top',bool('ontop') and 'On' or 'Off'},
        {'stats','Playback stats',stats.enabled and 'On' or 'Off'},
    }
end

local function current_filename(width)
    local filename=mp.get_property('filename','')
    -- Keep the end of long names visible so the extension is still readable.
    local glyph_width=filename:find('[\227-\244]') and 18 or 11
    local limit=math.floor(width/glyph_width)
    local offsets={}
    for offset in filename:gmatch('()[%z\1-\127\194-\244][\128-\191]*') do
        offsets[#offsets+1]=offset
    end
    if #offsets<=limit then return filename end
    local tail=math.floor(limit/3)
    return filename:sub(1,offsets[limit-tail]-1)..'…'..filename:sub(offsets[#offsets-tail+1])
end

local function draw_title_bar(is_idle)
    local size,padding=38,4
    local tab_x=W-size*3-padding
    rect(0,0,W,CAPTION_HEIGHT,0,theme.hover)
    -- The control tab rises from the title row into the draggable caption strip.
    shape(string.format('m 0 %d l %d %d b %d %d %d 0 %d 0 l %d 0 %d %d 0 %d',
        CAPTION_HEIGHT,tab_x-26,CAPTION_HEIGHT,tab_x-10,CAPTION_HEIGHT,tab_x-14,tab_x,W,W,TITLE_HEIGHT,TITLE_HEIGHT),theme.panel)
    rect(0,TITLE_HEIGHT-1,W,1,0,theme.line)
    region('caption',0,0,W,TITLE_HEIGHT)
    if not is_idle then
        local title_x=16
        text(title_x,CAPTION_HEIGHT/2,current_filename(tab_x-34-title_x),18,theme.text,4,600)
    end
    local maximized=bool('window-maximized')
    local buttons={
        {'minimize','Minimize',function() mp.set_property_native('window-minimized',true) end,'minimize'},
        {'maximize',maximized and 'Restore' or 'Maximize',toggle_maximize,maximized and 'restore' or 'maximize'},
        {'close','Close',function() mp.commandv('quit') end,'close'},
    }
    for i,item in ipairs(buttons) do
        local x=tab_x+(i-1)*size
        local hovered=region('caption-'..item[1],x,0,size,TITLE_HEIGHT,item[2],item[3])
        local fill=hovered and theme.hover or theme.panel
        if hovered then rect(x+1,1,size-2,CAPTION_HEIGHT-2,4,fill) end
        icon(item[4],x+size/2,CAPTION_HEIGHT/2,theme.text,fill)
    end
end

local function render_thumbnail(seek, scale, title_inset)
    local seconds = clamp((mx-seek.x)/seek.w,0,1)*seek.duration
    local height = math.min(130,seek.y-title_inset-98)
    local width = height*232/130
    local center = clamp(mx,width/2+8,W-width/2-8)
    local y,x = seek.y-height-94,center-width/2
    local ready = thumbnail.show(seconds,seek.duration,math.floor(x*scale),math.floor(y*scale),
        math.floor(width*scale),math.floor(height*scale))
    if ready then
        rect(x-2,y-2,width+4,height+33,8,theme.background)
        text(center,y+height+16,time(seconds),20,theme.text)
    else
        rect(center-43,seek.y-66,86,33,6,theme.background)
        text(center,seek.y-50,time(seconds),20,theme.text)
    end
end
local function update_pointer(ow,oh)
    if not ow or ow<=0 or oh<=0 then return end
    local px,py=mp.get_mouse_pos()
    mx,my=px/ow*W,py/oh*H
end
local function publish_overlay()
    if overlay.res_x==W and overlay.res_y==H and overlay.data==a.text then return end
    overlay.res_x=W;overlay.res_y=H;overlay.data=a.text;overlay:update()
end
render=function()
    sync_preference_keys()
    local ow,oh=mp.get_osd_size(); if not ow or oh==0 then return end
    thumbnail.set_enabled(settings.thumbnails)
    -- Keep logical units tied to monitor DPI. Fit only when the client is too small for the compact layout.
    local idle=bool('idle-active')
    local scale=layout.scale(ow,oh,prop('display-hidpi-scale',1),
        prop('display-width'),prop('display-height'),settings.control_scale,(panel.open or menu) and 405 or (idle and 300 or nil))
    W,H=math.floor(ow/scale+.5),math.floor(oh/scale+.5)
    update_pointer(ow,oh)
    a=assdraw.ass_new();regions={};first_active_region=1;alpha=0
    local next_theme=settings.themes[settings.theme]
    if next_theme~=theme then
        theme=next_theme
        panel_ui.theme=theme
        mp.set_property('options/background-color',theme.background_rgb)
    end
    local windowed=custom_title and not bool('fullscreen')
    local title_visible=windowed and (idle or panel.open or menu or caption_drag or bool('pause') or
        (bool('mouse-pos/hover') and my<TITLE_HEIGHT) or mp.get_time()-last_move<2.5)
    local title_inset=title_visible and TITLE_HEIGHT or 0
    if idle then rect(0,0,W,H,0,theme.background) end
    if panel.open then
        thumbnail.hide()
        panel.draw(settings,panel_ui,W,H,title_inset)
        if title_visible then draw_title_bar(idle) end
        publish_overlay()
        return
    end
    local seek_area
    if stats.enabled and not idle then stats.draw(panel_ui,W,audio.count,H,title_inset) end
    local x,y,pw,ph=layout.controller(W,H)
    local over_controller = not idle and bool('mouse-pos/hover') and mx>=x and mx<=x+pw and my>=y and my<=y+ph
    local visible=idle or bool('pause') or menu or dragging or over_controller or mp.get_time()-last_move<2.5
    -- UI fades in the last quarter-second before hiding.
    if not visible then
        thumbnail.hide()
        if title_visible then draw_title_bar(idle) end
        publish_overlay()
        return
    end
    if not idle and not bool('pause') and not menu and not dragging and not over_controller then
        alpha=math.floor(clamp((mp.get_time()-last_move-2.25)/.25,0,1)*255)
    end
    if idle then
        local center_y=(H+title_inset)/2
        draw_logo(W/2,center_y-83,42)
        text(W/2,center_y-4,W<370 and 'Drop a media file here' or 'Drop a video or audio file here',27,theme.muted)
        local width=math.min(164,(W-36)/2);local by=center_y+28
        local browse_x,open_x=W/2-width-6,W/2+6
        local browse_hover=region('browse',browse_x,by,width,46,'Browse media · Ctrl+B',browse)
        local open_hover=region('open',open_x,by,width,46,'Open file · Ctrl+O',open_file)
        rect(browse_x,by,width,46,8,browse_hover and theme.accent_hover or theme.accent)
        rect(open_x,by,width,46,8,open_hover and theme.hover or theme.panel)
        text(browse_x+width/2,by+23,'Browse Media…',21,theme.on_accent)
        text(open_x+width/2,by+23,'Open File…',21,theme.text)
    else
        rect(x-1,y-1,pw+2,ph+2,10,theme.line,75);rect(x,y,pw,ph,9,theme.panel,16)
        local center=x+pw/2
        local transport_left=center-22
        if pw>=335 then
            local skip_offset=math.min(68,61+(pw-335)/12)
            transport_left=center-skip_offset
            button('back',transport_left,y+3,34,32,'Back 10 seconds',function() mp.commandv('seek',-10,'relative+exact') end,'back')
            button('next',center+skip_offset-34,y+3,34,32,'Forward 10 seconds',function() mp.commandv('seek',10,'relative+exact') end,'next')
        end
        button('play',center-22,y+2,44,34,bool('pause') and 'Play · Space' or 'Pause · Space',playback.play,bool('pause') and 'play' or 'pause')
        button('mute',x+9,y+4,28,30,'Mute · M',playback.mute,'volume')
        local vx=x+44;local vw=math.min(62,transport_left-vx-9)
        local volume=clamp(prop('volume',75),0,100)
        local volume_hover=region('volume',vx-5,y+3,vw+10,32,string.format('Volume · %.0f%%',volume),nil,
            function(xx) mp.set_property_number('volume',clamp((xx-vx)/vw,0,1)*100) end)
        rect(vx,y+17,vw,4,2,theme.track)
        rect(vx,y+17,vw*volume/100,4,2,theme.accent)
        circle(vx+vw*volume/100,y+19,volume_hover and 6 or 5,theme.accent_hover)
        button('options',x+pw-75,y+4,30,30,'Playback menu and Preferences',function() menu_anchor=nil;menu=not menu end,'more')
        button('fullscreen',x+pw-39,y+4,30,30,'Fullscreen · F',playback.fullscreen,'full')
        local duration=prop('duration');local pos=prop('time-pos')
        local inline_time=pw>=390
        local sx=x+(inline_time and 77 or 14);local sw=pw-2*(sx-x)
        local sy=y+(inline_time and 49 or 46)
        if dragging and dragging.id=='seek' then pos=clamp((dragging.pending_x-sx)/sw,0,1)*duration end
        rect(sx,sy-1,sw,3,1,theme.track);local fraction=duration>0 and clamp(pos/duration,0,1) or 0
        rect(sx,sy-1,math.max(1,sw*fraction),3,1,theme.accent);circle(sx+sw*fraction,sy,4.5,theme.text)
        region('seek',sx-5,sy-10,sw+10,20,'Scrub',nil,function(xx) if duration>0 then mp.commandv('seek',clamp((xx-sx)/sw,0,1)*duration,'absolute+exact') end end)
        seek_area = {x=sx,w=sw,y=sy-10,duration=duration}
        local ty=inline_time and sy or y+62
        text(x+11,ty,time(pos),16,theme.muted,4);text(x+pw-11,ty,'−'..time(duration-pos),16,theme.muted,6)
        if prop('speed',1)~=1 then
            text(inline_time and center+pw*.25 or center,inline_time and y+19 or ty,string.format('%g×',prop('speed',1)),15,theme.muted)
        end
    end
    if menu then
        first_active_region=#regions+1
        local rows={{'Open File…','Ctrl+O',open_file}}
        for _,option in ipairs(playback_options()) do
            rows[#rows+1]={option[2],option[3],playback[option[1]]}
        end
        rows[#rows+1]={'Preferences','Ctrl+,',toggle_preferences,'gear'}
        rows[#rows+1]={'Accessible Controls','F6',show_accessible_controls}
        rows[#rows+1]={'Browse Media…','Ctrl+B',browse}
        local xx,yy,mw,mh,row_height=layout.menu(W,H,title_inset,#rows,menu_anchor)
        local label_size=math.min(row_height-4,mw<285 and 20 or 24)
        rect(xx-1,yy-1,mw+2,mh+2,10,theme.line);rect(xx,yy,mw,mh,9,theme.panel)
        for i,row in ipairs(rows) do
            local ry=yy+6+(i-1)*row_height
            local center=ry+row_height/2
            if region('row'..i,xx+5,ry,mw-10,row_height,row[1],row[3]) then rect(xx+5,ry,mw-10,row_height,5,theme.selected) end
            if row[4] then icon(row[4],xx+24,center) end
            text(xx+(row[4] and 44 or 16),center,row[1],label_size,theme.text,4)
            text(xx+mw-16,center,row[2],math.min(21,row_height-4),theme.muted,6)
        end
    end
    if title_visible then alpha=0;draw_title_bar(idle) end
    local r=hit()
    if not r or r.id~='seek' then hide_seek_preview=false end
    if not menu and settings.thumbnails and seek_area and seek_area.duration>0 and W>=250 and
        not hide_seek_preview and
        bool('mouse-pos/hover') and mp.get_property_native('focused',true) and
        ((dragging and dragging.id=='seek') or (r and r.id=='seek')) then
        render_thumbnail(seek_area,oh/H,title_inset)
    else thumbnail.hide() end
    if r and r.label and r.id~='seek' and not menu then
        local bottom=r.y>=y
        local th=bottom and 26 or 34
        local ty=bottom and y-th/2-5 or r.y+r.h+24
        local tw=math.min(W-10,#r.label*(bottom and 8 or 10)+22)
        local tx=clamp(r.x+r.w/2,tw/2+5,W-tw/2-5)
        rect(tx-tw/2,ty-th/2+3,tw,th,5,'000000',84,4)
        rect(tx-tw/2,ty-th/2,tw,th,5,theme.tooltip)
        text(tx,ty,r.label,bottom and 16 or 21,theme.text)
    end
    publish_overlay()
end
local function activate(r, single_press)
    if r then
        if panel.open then panel.keyboard=false end
        if r.fn then r.fn() end
    elseif menu then menu=false
    elseif not panel.open and not bool('idle-active') then
        cancel_pending_pause()
        local delay=prop('options/input-doubleclick-time',300)/1000
        if single_press or delay<=0 then mp.commandv('cycle','pause')
        else
            pending_pause=mp.add_timeout(delay,function()
                pending_pause=nil
                mp.commandv('cycle','pause')
            end)
        end
    end
end
local function release_pointer(canceled)
    local held,source=dragging,pressed
    cancel_drag()
    if held and held.id=='seek' then hide_seek_preview=true;thumbnail.hide() end
    if canceled or not bool('mouse-pos/hover') then return end
    if held then
        -- The thumbnail shows the held position. Seek the main video once on release.
        if held.id=='seek' then held.slide(held.pending_x) end
    else
        local r=hit()
        if source==(r and r.id or 'surface') then activate(r,false) end
    end
end
local function recover_release()
    -- Windows can release capture without a matching mpv button-up event.
    if not native_press or primary_mouse_down() then return end
    update_pointer(mp.get_osd_size())
    release_pointer(false)
    mp.commandv('keyup','MBTN_LEFT')
end
local function move()
    last_move=mp.get_time()
    update_pointer(mp.get_osd_size())
    recover_release()
    if caption_drag and (math.abs(mx-caption_drag.x)>3 or math.abs(my-caption_drag.y)>3) then
        cancel_drag()
        mp.commandv('begin-vo-dragging')
    end
    if dragging then
        dragging.pending_x=mx
        if dragging.id~='seek' then dragging.slide(mx) end
    end
end
local function click(event)
    last_move=mp.get_time()
    update_pointer(mp.get_osd_size())
    local r=hit()
    local target=r and r.id or 'surface'
    if event.event=='up' then
        release_pointer(event.canceled)
    elseif event.event=='down' or event.event=='press' then
        cancel_drag()
        native_press=event.event=='down' and primary_mouse_down and primary_mouse_down() or false
        if r and r.slide then
            if event.event=='down' then
                dragging=r
                dragging.pending_x=mx
                if dragging.id=='seek' then hide_seek_preview=false end
            end
            if event.event=='press' or r.id~='seek' then r.slide(mx) end
        elseif event.event=='press' then activate(r,true)
        else
            pressed=target
            if target=='caption' then caption_drag={x=mx,y=my} end
        end
    end
end
mp.add_forced_key_binding('MBTN_LEFT','quick-click',click,{complex=true})
mp.add_forced_key_binding('MBTN_LEFT_DBL','quick-double-click',function()
    cancel_pending_pause()
    render()
    local target=hit()
    if target and target.id=='caption' then cancel_drag();toggle_maximize()
    elseif not target and not panel.open and not menu then cancel_drag();mp.commandv('cycle','fullscreen') end
end)
mp.add_forced_key_binding('mouse_move','quick-move',move)
mp.add_forced_key_binding('mouse_leave','quick-leave',function() cancel_drag();render() end)
mp.observe_property('focused','bool',function(_,focused)
    if focused==false then cancel_drag();cancel_pending_pause();render() end
end)
mp.register_script_message('quick-open',open_file)
mp.register_script_message('quick-stats',function() toggle_stats();render() end)
mp.register_script_message('quick-preferences',function()
    toggle_preferences()
    panel.keyboard=panel.open
    last_move=mp.get_time();render()
end)
mp.register_script_message('quick-menu',function()
    cancel_drag();cancel_pending_pause()
    if not panel.open then menu_anchor=nil;menu=not menu end
    last_move=mp.get_time();render()
end)
local function context_menu()
    cancel_drag();cancel_pending_pause()
    if not panel.open then
        local ow,oh=mp.get_osd_size()
        update_pointer(ow,oh)
        menu_anchor=bool('mouse-pos/hover') and {clamp(mx/W,0,1),clamp(my/H,0,1)} or nil
        menu=true
    end
    last_move=mp.get_time();render()
end
-- A forced binding also upgrades users who keep their customized input.conf.
mp.add_forced_key_binding('MBTN_RIGHT','quick-pointer-context',context_menu)
mp.register_script_message('quick-context-menu',context_menu)
mp.register_script_message('quick-escape',function()
    cancel_drag()
    cancel_pending_pause()
    if panel.open then panel.escape(settings)
    elseif menu then menu=false
    elseif bool('fullscreen') then mp.set_property_native('fullscreen',false) end
    last_move=mp.get_time();render()
end)
mp.register_event('start-file',function() cancel_drag();cancel_pending_pause();hide_seek_preview=false end)
mp.register_event('file-loaded',function() last_move=mp.get_time();menu=false;mp.set_property_native('pause',false) end)
mp.register_event('end-file',function(e) if e.reason=='error' then mp.osd_message('Unable to play this file: '..(e.error or 'unsupported media'),5) end end)
-- The render timer already tracks playback position. Redrawing on every video
-- frame as well can crowd out input while a large window is resizing.
for _,p in ipairs({'pause','volume','mute','fullscreen','window-maximized','idle-active','filename','speed','loop-file','osd-dimensions'}) do mp.observe_property(p,'native',function() render() end) end
mp.add_periodic_timer(.05,function()
    recover_release()
    render()
end)

local function accessible_state()
    local idle=bool('idle-active')
    return {
        title=idle and 'No media open' or mp.get_property('media-title','Current media'),
        idle=idle, paused=bool('pause'), muted=bool('mute'), fullscreen=bool('fullscreen'),
        duration=prop('duration'), position=prop('time-pos'), volume=prop('volume',75),
        seekable=bool('seekable'), options=playback_options(),
    }
end

playback.volume=function(value) mp.set_property_number('volume',clamp(value,0,100)) end
playback.seek=function(value)
    if bool('seekable') then mp.commandv('seek',clamp(value,0,prop('duration')),'absolute+exact') end
end
show_accessible_controls=access.bind(settings,panel,accessible_state,playback,function()
    cancel_drag();cancel_pending_pause()
    if panel.open then panel.toggle(settings) end
    menu=false
    render()
end)
mp.add_forced_key_binding('F6','quick-accessible-controls',show_accessible_controls)
mp.add_forced_key_binding('Ctrl+b','quick-browse-media',browse)
