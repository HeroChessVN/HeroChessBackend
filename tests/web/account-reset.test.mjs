import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';
const code = fs.readFileSync(new URL('../../HeroChess.Api/wwwroot/account/reset-password.js', import.meta.url), 'utf8');
function setup(hash = '#email=test%40example.com&code=secret-code', status = 200) {
  const fields = Object.fromEntries(['reset-form','submit','result','password','confirm'].map(id=>[id,{value:'',hidden:false,disabled:false,textContent:''}]));
  let submit, replaced;
  const calls=[];
  fields['reset-form'].addEventListener = (_, fn) => { submit=fn; };
  fields['reset-form'].reset = () => { fields.password.value=''; fields.confirm.value=''; };
  vm.runInNewContext(code, {
    URLSearchParams, window:{location:{hash,pathname:'/account/reset-password.html'}},
    history:{replaceState:(_,__,url)=>{replaced=url;}}, document:{getElementById:id=>fields[id]},
    fetch:async (url,options)=>{calls.push({url,options});return {ok:status===200,status};}
  });
  return {fields,calls,get replaced(){return replaced;},submit:async (password='Password123',confirm=password)=>{
    fields.password.value=password;fields.confirm.value=confirm;await submit({preventDefault(){}});
  }};
}
test('missing token disables form without network requests',()=>{
 const s=setup('');assert.equal(s.fields['reset-form'].hidden,true);assert.equal(s.calls.length,0);
});
test('token is removed from address and sent only in JSON to same origin',async()=>{
 const s=setup();assert.equal(s.replaced,'/account/reset-password.html');await s.submit();
 assert.equal(s.calls.length,1);assert.equal(s.calls[0].url,'/api/v1/auth/resetPassword');
 assert.deepEqual(JSON.parse(s.calls[0].options.body),{email:'test@example.com',resetCode:'secret-code',newPassword:'Password123'});
 assert.equal(s.fields['reset-form'].hidden,true);assert.equal(s.fields.password.value,'');
});
test('mismatch and weak password never send a request',async()=>{
 const s=setup();await s.submit('Password123','different');await s.submit('short');assert.equal(s.calls.length,0);
});
test('expired link allows requesting a new email without claiming success',async()=>{
 const s=setup(undefined,400);await s.submit();assert.match(s.fields.result.textContent,/hết hạn/);assert.equal(s.fields.submit.disabled,false);
});
test('rate limit displays a wait message',async()=>{
 const s=setup(undefined,429);await s.submit();assert.match(s.fields.result.textContent,/quá nhanh/);
});
