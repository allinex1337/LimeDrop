const fs=require('node:fs'),z=require('node:zlib'), designs=require('./pixels.json')
function uint(n){let b=Buffer.alloc(4);b.writeUInt32BE(n);return b}
function chunk(type,data){
  const payload=Buffer.concat([Buffer.from(type),data])
  return Buffer.concat([uint(data.length),payload,uint(z.crc32(payload))])
}
function png(rows,scale){
  const n=16*scale,raw=Buffer.alloc(n*(1+n*4))
  for(let y=0;y<n;y++)for(let x=0;x<n;x++)
    raw.writeUInt32BE(rows[Math.floor(y/scale)][Math.floor(x/scale)],y*(1+n*4)+1+x*4)
  return Buffer.concat([Buffer.from('89504e470d0a1a0a','hex'),
    chunk('IHDR',Buffer.concat([uint(n),uint(n),Buffer.from([8,6,0,0,0])])),
    chunk('IDAT',z.deflateSync(raw)),chunk('IEND',Buffer.alloc(0))])
}
function frame({id,colors,rows},t){
  const pixels=Array.from({length:16},()=>Array(16).fill(0))
  function dot(x,y,c){
    if(x>=0&&x<16&&y>=0&&y<16)
      pixels[y][x]=c==='.'?0:parseInt(colors[Number(c)-1||c.charCodeAt(0)-97]+'ff',16)
  }
  const p=t%16, blink=t===8||t===26, left=t>=9&&t<21
  let dx=0,dy=Math.floor((16-rows.length)/2)
  if(id==='Frog')dy+=t===15||t===20?1:t>15&&t<20?-1:0
  if(id==='Byte')dy+=[0,-1,-1,0,0,1,1,0][p>>1]
  if(id==='Fox'&&p>=11&&p<=13)dy++
  if(id==='Glide'){dx=[0,0,-1,-1,0,0,0,0][p>>1];dy+=[0,-1,-1,0,0,1,1,0][p>>1]}
  if(id==='Meteor'&&p%8>=4){dx=-1;dy++}
  if(id==='Prism')dy+=[0,-1,-1,0,0,1,1,0][p>>1]
  if(id==='Zap'&&[4,6,7].includes(p))dx=p===6?1:-1
  for(let y=0;y<rows.length;y++)for(let x=0;x<16;x++){
    let c=rows[y][x],u=x+dx,v=y+dy
    if(c==='.')continue
    switch(id){
      case 'Sprout': if(y<5)u+=[0,1,1,0,0,-1,-1,0][p>>1]
        if(y>=8&&y===8+p%8)c='a'; break
      case 'Meteor': if((x+y<10||x>12)&&((x+y+t)%4<2))continue;break
      case 'Tape': if(c==='7')c='6';break
      case 'Prism': if((x+y+32-t)%16===0)c='a';break
      case 'Zap': if(y===p||y===p-1)c='a';break
      case 'Pulse': if([2,3,6].includes(p)){
        u=Math.round(7.5+(x-7.5)*.84);v=Math.round(7.5+(v-7.5)*.84)
      }break
      case 'Byte': if(y>=11&&((x+t)%6)<3)v--;break
      case 'Fox': if(y<3&&(t===5||t===21))u+=x<8?1:-1;break
    }
    dot(u,v,c)
  }
  if(id==='Tape'){
    const [a,b]=[[0,-1],[1,0],[0,1],[-1,0]][(p>>1)%4]
    for(const x of [5,11]){dot(x,6,'e');dot(x+a,6+b,'7')}
  }
  if(['Frog','Byte','Fox'].includes(id)){
    const fox=id==='Fox', frog=id==='Frog', top=dy+(fox?7:frog?2:4)
    for(const x of fox?[2,10]:frog?[3,10]:[5,10]){
      for(let j=0;j<(fox?2:3);j++)for(let i=0;i<3;i++){
        let c=fox?'6':frog?'6':'7'
        if(blink)c=j===1?'e':'b'
        else if((left?i<2:i>0)&&(fox||j>0||frog&&i=== (left?0:2)))c='e'
        dot(x+i,top+j,c)
      }
    }
  }
  return pixels
}
// One 32-tick loop per icon, with references to deduplicated PNGs.
const output=[]
for(const design of designs){
  const unique=[], indices=[]
  for(let t=0;t<32;t++){
    const image=png(frame(design,t),2)
    let i=unique.findIndex(b=>b.equals(image))
    if(i<0)i=unique.push(image)-1
    indices.push(i)
  }
  output.push(Buffer.from([unique.length,...indices]))
  for(const image of unique)output.push(Buffer.from([image.length&255,image.length>>8]),image)
  console.log(design.id,unique.length)
}
fs.writeFileSync('Icons/loops.bin',Buffer.concat(output))
if(process.argv[2]){
  const dir=process.argv[2];fs.mkdirSync(dir,{recursive:true})
  const frames=[]
  for(let t=0;t<32;t++){
    const icons=designs.map(d=>frame(d,t))
    fs.writeFileSync(dir+'/frog'+t+'.png',png(icons[4],8))
    const b=Buffer.alloc(600*240*3)
    for(let y=0;y<240;y++)for(let x=0;x<600;x++){
      const u=Math.floor((x%120-20)/5),v=Math.floor((y%120-20)/5)
      const pixel=icons[Math.floor(y/120)*5+Math.floor(x/120)][v]?.[u]
      b.writeUIntBE(pixel?pixel>>>8:0x11151b,(y*600+x)*3,3)
    }
    frames.push(b)
  }
  fs.writeFileSync(dir+'/gallery.rgb',Buffer.concat(frames))
}

const frog=frame(designs[4],0)
const blocks=['icp4','icp5','icp6','ic07','ic08','ic09','ic10'].map((type,i)=>{
  const data=png(frog,2**i)
  return Buffer.concat([Buffer.from(type),uint(data.length+8),data])
})
const icns=Buffer.concat(blocks)
fs.writeFileSync('Icons/Frog.icns',Buffer.concat([Buffer.from('icns'),uint(icns.length+8),icns]))
